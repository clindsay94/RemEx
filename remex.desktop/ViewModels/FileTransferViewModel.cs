using System.ComponentModel;
using System.Globalization;
using System.Collections.ObjectModel;
using System.IO.Enumeration;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Remex.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Desktop.Services;
using Remex.Desktop.Services.FileTransfer;

namespace Remex.Desktop.ViewModels;

/// <summary>How the remote file list is ordered.</summary>
public enum FileSortField
{
    Name,
    Size,
    Modified,
}

/// <summary>A single tappable breadcrumb segment: a display label and the remote path it navigates to.</summary>
public sealed record BreadcrumbSegment(string Label, string Path);

/// <summary>
/// Rich remote file-manager view-model (plan §WP10). Browses the connected host's shared roots with
/// breadcrumbs, sort, search, multi-select copy/move/mkdir/delete, a properties + thumbnail pane, a
/// full-device volumes list, a local transfer queue, and drag-drop upload. New v3
/// features are gated on the host's advertised <see cref="FileTransferClient.Capabilities"/> so nothing v3
/// is ever sent to a v2 peer.
/// </summary>
public sealed partial class FileTransferViewModel : ObservableObject, IDisposable
{
    private readonly ConnectionViewModel _connection;
    private readonly ILogger<FileTransferViewModel> _logger;

    /// <summary>The PC's own host, over the desktop's connection to it. Always there.</summary>
    private readonly FileTransferClient _pcClient;

    /// <summary>
    /// Whichever source is selected: <see cref="_pcClient"/>, or a client over a phone connection
    /// (RemEx-xt0af). Every browse, search, metadata and thumbnail call goes through this one field,
    /// which is what lets the whole screen point at a phone without a second copy of its logic.
    /// </summary>
    private FileTransferClient _client;

    /// <summary>Bumped by every browse, so only the newest one may change the listing or its error.</summary>
    private int _browseRequest;

    /// <summary>Resolves the host's phone relay on every use; see the constructor.</summary>
    private readonly Func<IPhoneFileAccess?> _resolvePhoneAccess;

    /// <summary>Resolves the host's phone transfer engine on every use; see the constructor.</summary>
    private readonly Func<IPhoneFileTransfers?> _resolvePhoneTransfers;

    /// <summary>The relay this view model is subscribed to for phone arrivals and departures.</summary>
    private IPhoneFileAccess? _subscribedPhoneAccess;

    /// <summary>The live phone connection while a phone is the source; null for This PC.</summary>
    private IPhoneFileConnection? _phoneConnection;

    /// <summary>The client over <see cref="_phoneConnection"/>; owned and disposed with it.</summary>
    private FileTransferClient? _phoneClient;

    // Server-ordered snapshot of the current folder; the display list is a sorted projection of this.
    private readonly List<FileEntry> _rawEntries = new();

    private CancellationTokenSource? _searchCts;

    // ── Copy/cut clipboard (drives the v3 copy/move ops via a familiar paste flow) ──
    private readonly List<FileEntry> _clipboard = new();
    private string? _clipboardRootId;
    private string _clipboardFolder = string.Empty;
    private bool _clipboardIsMove;

    /// <summary>Wired by the view to a native file-open picker (for upload).</summary>
    public Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? PickUploadFileAsync { get; set; }

    /// <summary>Wired by the view to a native file-save picker (for download).</summary>
    public Func<FilePickerSaveOptions, Task<IStorageFile?>>? PickDownloadDestinationAsync { get; set; }

    /// <summary>Wired by the view to a native folder picker (for folder upload / folder download).</summary>
    public Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>? PickLocalFolderAsync { get; set; }

    /// <summary>Wired by the view so the VM can select every entry in the list for a multi-select op.</summary>
    public Action? SelectAllEntries { get; set; }

    /// <summary>
    /// Whether this view model built <see cref="TransferQueue"/> itself and must dispose it, versus
    /// receiving ShellViewModel's shared instance (RemEx-rjnbo.1) - a shared queue outlives any one
    /// page and belongs to whoever constructed it.
    /// </summary>
    private readonly bool _ownsTransferQueue;

    public FileTransferViewModel(
        ConnectionViewModel connection,
        ILogger<FileTransferViewModel>? logger = null,
        ILogger<FileTransferQueue>? queueLogger = null,
        FileTransferQueue? transferQueue = null,
        FileTransferClient? client = null,
        Func<IPhoneFileAccess?>? phoneAccess = null,
        Func<IPhoneFileTransfers?>? phoneTransfers = null,
        DashboardLayoutService? layoutService = null)
    {
        _connection = connection;
        _layoutService = layoutService;
        _logger = logger ?? NullLogger<FileTransferViewModel>.Instance;

        // RESOLVED ON EVERY USE, NEVER CACHED (RemEx-xt0af). The host publishes its container after it
        // starts and this view model can be built first; a cached null would hide every phone for the
        // rest of the session — the mistake IClientSessionSource's remarks record from RemEx-n8xk.
        // Tests pass their own fakes.
        _resolvePhoneAccess = phoneAccess ?? EmbeddedHostServiceLocator.TryResolve<IPhoneFileAccess>;
        _resolvePhoneTransfers = phoneTransfers ?? EmbeddedHostServiceLocator.TryResolve<IPhoneFileTransfers>;

        // THE SEAM THAT LETS THE CONFLICT FLOW BE TESTED AT ALL, and it is the join this repo's own
        // splitting rule insists on landing with the logic (AGENTS.md). FileTransferClient already
        // takes IFileTransferConnection so a test can answer a paste with `destination_exists`; what
        // was missing was any way to hand that client to this view model, which built its own from a
        // ConnectionViewModel that no test can make speak. Production passes nothing and is unchanged.
        //
        // The connector moves uploads to this PC's own host onto the binary /ws/files channel (perf
        // audit P1-5); any other host keeps the legacy path. Read lazily, so a changed host address
        // is picked up on the next upload.
        _pcClient = client ?? new FileTransferClient(
            connection,
            new LoopbackFileChannelConnector(() => connection.HostAddress, _logger));
        _client = _pcClient;
        Sources.Add(FileSourceOption.ThisPc);
        _selectedSource = FileSourceOption.ThisPc;

        // SHARED WITH ShellViewModel WHEN SUPPLIED (RemEx-rjnbo.1). The Files-nav badge needs a live
        // transfer count before this view model has ever been built - it is lazily constructed on
        // first navigation - so ShellViewModel owns one queue eagerly and hands it in here instead of
        // this view model building a second, disagreeing one. Every other caller (every existing
        // test) still gets its own queue, passed explicitly for the reason ShellViewModel's own
        // construction site already documents: this view model is hand-constructed rather than
        // DI-resolved, so a constructor default silently degrades to no logger and discards every
        // transfer-failure diagnostic (RemEx-6tvh).
        _ownsTransferQueue = transferQueue is null;
        TransferQueue = transferQueue ?? new FileTransferQueue(post: null, logger: queueLogger);
        TransferQueue.Changed += OnQueueChanged;
        TransferQueue.ItemCompleted += OnTransferCompleted;
        _connection.PropertyChanged += OnConnectionPropertyChanged;
        LocalizationService.Instance.PropertyChanged += OnLocaleChanged;

        // These two properties are created once and only ever mutated, never reassigned, so
        // CollectionChanged really is a complete signal that their counts moved. That is worth
        // stating because it is the assumption the empty states rest on: had either been an
        // [ObservableProperty] that gets a fresh instance assigned, this subscription would follow
        // the old instance and the empty state would silently stop updating.
        RemoteEntries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowEmptyFolder));
        SearchResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowNoSearchResults));

        // The explorer half (2026-10-08 redesign): FileTransferViewModel.Explorer.cs.
        Tree = new FileTreeViewModel(ClientForAsync, _logger);
        Preview = new FilePreviewViewModel(ClientForAsync, _logger);
        InitializeExplorer();
        _ = InitializeAsync();
    }

    // ─── Transfer queue ───────────────────────────────────────────────────────

    public FileTransferQueue TransferQueue { get; }

    public bool HasQueueItems => TransferQueue.Items.Count > 0;

    public bool HasActiveTransfer => TransferQueue.Items.Any(i => i.IsActive);

    private void OnQueueChanged()
    {
        OnPropertyChanged(nameof(HasQueueItems));
        OnPropertyChanged(nameof(HasActiveTransfer));
        CancelAllTransfersCommand.NotifyCanExecuteChanged();
        TrackQueueItems();
    }

    /// <summary>Records a successful user-driven transfer in the Home "Recent activity" feed.</summary>
    private static void OnTransferCompleted(FileTransferQueueItem item)
    {
        var kind = item.Kind switch
        {
            FileTransferQueueKind.Upload => ActivityKind.FileUploaded,
            FileTransferQueueKind.Download => ActivityKind.FileDownloaded,
            FileTransferQueueKind.SendToPhone => ActivityKind.FileSent,
            _ => ActivityKind.FileUploaded,
        };
        ActivityService.Instance.Record(kind, item.FileName);
    }

    [RelayCommand]
    private void ClearCompletedTransfers() => TransferQueue.ClearCompleted();

    /// <summary>Stops everything still in flight or waiting. Enabled only while there is something to stop.</summary>
    [RelayCommand(CanExecute = nameof(HasCancellableTransfers))]
    private void CancelAllTransfers() => TransferQueue.CancelAll();

    private bool HasCancellableTransfers() => TransferQueue.Items.Any(item => !item.IsTerminal);

    // ─── Capabilities (v3 gating) ─────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(CutSelectionCommand))]
    private bool _supportsCopyMove;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewFolderCommand))]
    private bool _supportsMkdir;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private bool _supportsSearch;

    [ObservableProperty]
    private bool _supportsFullBrowse;

    /// <summary>
    /// True when the host answers <c>file_manifest_request</c>, i.e. a remote FOLDER can be downloaded.
    /// Folder UPLOAD deliberately does not read this: the client walks its own tree and sends ordinary
    /// per-file uploads, which every v2 host already accepts.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadFolderCommand))]
    private bool _supportsFolderTransfer;

    private void RefreshCapabilityFlags()
    {
        // A PHONE IS BROWSED, AND MANAGED ONLY WHEN IT SAYS SO (RemEx-xt0af, RemEx-fgmne). The phone
        // advertises copy, move and mkdir because it answers them for a phone-side UI, but whether a PC
        // may use them is the person's switch on the phone ("Let your PC change files"), reported as
        // pcChanges. The relay refuses to send them to a phone that has not said so, so offering the
        // buttons would only produce a refusal.
        PhoneAllowsChanges = IsPhoneSource && _client.SupportsPcChanges;
        var mayChange = !IsPhoneSource || PhoneAllowsChanges;
        SupportsCopyMove = mayChange
            && _client.SupportsOp(FileManageOperations.Copy) && _client.SupportsOp(FileManageOperations.Move);
        SupportsMkdir = mayChange && _client.SupportsOp(FileManageOperations.Mkdir);
        SupportsSearch = _client.SupportsV3 && _client.SupportsOp("search");
        SupportsFullBrowse = _client.SupportsFullBrowse;
        SupportsFolderTransfer = _client.SupportsV3 && _client.SupportsOp("manifest");
        OnPropertyChanged(nameof(ShowVolumesButton));
        LoadVolumesCommand.NotifyCanExecuteChanged();
        ShowPropertiesCommand.NotifyCanExecuteChanged();
    }

    // ─── Source: This PC, or a paired phone (RemEx-xt0af) ─────────────────────

    /// <summary>
    /// Where the file list comes from: this PC's own shared folders, then every paired phone that is
    /// connected right now.
    /// </summary>
    public ObservableCollection<FileSourceOption> Sources { get; } = new();

    [ObservableProperty]
    private FileSourceOption? _selectedSource;

    /// <summary>True while a phone is the source.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManageFiles))]
    [NotifyPropertyChangedFor(nameof(CanChangeFiles))]
    [NotifyPropertyChangedFor(nameof(ShowVolumesButton))]
    private bool _isPhoneSource;

    /// <summary>
    /// True while the phone being browsed has said its owner lets the PC change its files (RemEx-fgmne).
    /// Always false for This PC and for a phone that has not said so (an older phone, or the switch off).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeFiles))]
    [NotifyCanExecuteChangedFor(nameof(UploadFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartRenameCommand))]
    private bool _phoneAllowsChanges;

    /// <summary>
    /// Pin, remove folder and verify hash: offered for This PC only. A phone's shared folders are
    /// the phone's to change, and hashing is not part of what the PC may ask a phone.
    /// </summary>
    public bool CanManageFiles => !IsPhoneSource;

    /// <summary>
    /// Rename, delete and upload folder: offered for This PC, and for a phone only while it allows the PC to
    /// change its files. New folder, copy, cut and paste follow <see cref="SupportsMkdir"/> and
    /// <see cref="SupportsCopyMove"/>, which carry the same gate.
    /// </summary>
    public bool CanChangeFiles => !IsPhoneSource || PhoneAllowsChanges;

    /// <summary>
    /// The whole-device button is shown for a PHONE that has turned on whole-device browsing, and for
    /// nothing else.
    /// </summary>
    /// <remarks>
    /// THIS USED TO SHOW FOR THE PC ITSELF, AND COULD NEVER WORK THERE (RemEx-xt0af). It sent
    /// <c>file_volumes_request</c> over the desktop's own loopback connection — asking this PC to list
    /// this PC's drives — and the host refused it with "A paired client identity is required to browse
    /// volumes", because a loopback connection never proves an identity (RemEx-4215). The person at
    /// the PC already has File Explorer for their own drives; the button now means the phone's.
    /// </remarks>
    public bool ShowVolumesButton => IsPhoneSource && SupportsFullBrowse;

    /// <summary>Whether the selected source can be talked to right now.</summary>
    private bool IsSourceConnected => IsPhoneSource
        ? _phoneConnection?.IsConnected == true
        : _connection.IsConnected;

    /// <summary>The selected phone's client id, or null for This PC.</summary>
    private string? SelectedPhoneId => IsPhoneSource ? _phoneConnection?.ClientId : null;

    partial void OnSelectedSourceChanged(FileSourceOption? oldValue, FileSourceOption? newValue)
    {
        if (_suppressSourceSwitch)
            return;

        if (newValue is null)
        {
            // The picker briefly reports nothing while its list is rebuilt; This PC is always there.
            SelectedSource = Sources.FirstOrDefault() ?? FileSourceOption.ThisPc;
            return;
        }

        if (oldValue is not null && newValue.SameSourceAs(oldValue))
            return;

        SwitchSource(newValue);
    }

    /// <summary>
    /// Points the whole screen at <paramref name="source"/>: drops the old phone connection, opens the
    /// new one, clears what was on screen, and lists the new source's folders.
    /// </summary>
    private void SwitchSource(FileSourceOption source)
    {
        ClosePhoneConnection();

        if (source.ClientId is { } clientId)
        {
            var access = _resolvePhoneAccess();
            try
            {
                if (access is null)
                    throw new PhoneNotConnectedException();

                var connection = access.Open(clientId);
                _phoneConnection = connection;
                _phoneClient = new FileTransferClient(connection);
                _client = _phoneClient;
                connection.Disconnected += OnPhoneDisconnected;
                IsPhoneSource = true;
            }
            catch (PhoneNotConnectedException ex)
            {
                _logger.LogInformation(ex, "The chosen phone is not connected any more");
                ReturnToThisPc();
                SetStatus(() => LocalizationService.Instance["FileTransfer_PhoneNotConnected"]);
                RefreshSources();
                return;
            }
        }
        else
        {
            _client = _pcClient;
            IsPhoneSource = false;
        }

        ResetForNewSource();
        StatusText = string.Empty;
        _ = LoadRemoteRootsAsync();
    }

    /// <summary>Selects This PC without re-entering <see cref="SwitchSource"/> for a phone.</summary>
    private void ReturnToThisPc()
    {
        ClosePhoneConnection();
        _client = _pcClient;
        IsPhoneSource = false;
        ResetForNewSource();
        if (SelectedSource?.ClientId is not null)
        {
            _suppressSourceSwitch = true;
            try
            {
                SelectedSource = Sources.FirstOrDefault(s => s.ClientId is null) ?? FileSourceOption.ThisPc;
            }
            finally
            {
                _suppressSourceSwitch = false;
            }
        }
    }

    /// <summary>Clears everything the previous source put on screen.</summary>
    private void ResetForNewSource()
    {
        EndConflictPrompt(FileConflictAction.Cancel);
        ClearSearch();
        CloseProperties();
        _clipboard.Clear();
        _clipboardRootId = null;
        RemoteRoots.Clear();
        SelectedRemoteRoot = null;
        Volumes.Clear();
        FullBrowseGranted = false;
        OnPropertyChanged(nameof(HasVolumes));
        SupportsCopyMove = false;
        SupportsMkdir = false;
        PhoneAllowsChanges = false;
        SupportsSearch = false;
        SupportsFullBrowse = false;
        SupportsFolderTransfer = false;
        OnPropertyChanged(nameof(ShowVolumesButton));
        NotifySourceDependentCommands();
    }

    private void ClosePhoneConnection()
    {
        if (_phoneConnection is { } connection)
        {
            connection.Disconnected -= OnPhoneDisconnected;
            _phoneConnection = null;
            _phoneClient?.Dispose();
            _phoneClient = null;
            connection.Dispose();
        }
    }

    /// <summary>
    /// Where phone arrivals and departures are handed to the UI thread. They are raised on the host's
    /// session threads. A seam for the reason <c>CanvasDashboardViewModel.Dispatch</c> is one: a test
    /// runs the posted work itself instead of depending on Avalonia's dispatcher.
    /// </summary>
    internal Action<Action> PostToUi { get; set; } = work => Dispatcher.UIThread.Post(work);

    /// <summary>The phone being browsed went away: back to This PC, and say why.</summary>
    private void OnPhoneDisconnected()
    {
        PostToUi(() =>
        {
            if (!IsPhoneSource)
                return;

            ReturnToThisPc();
            SetStatus(() => LocalizationService.Instance["FileTransfer_PhoneDisconnected"]);
            RefreshSources();
            _ = LoadRemoteRootsAsync();
        });
    }

    private void OnPhoneAvailabilityChanged() => PostToUi(RefreshSources);

    /// <summary>
    /// Rebuilds the phone half of <see cref="Sources"/> from the host's current list, keeping the
    /// selection when that phone is still there.
    /// </summary>
    internal void RefreshSources()
    {
        var access = _resolvePhoneAccess();
        if (!ReferenceEquals(access, _subscribedPhoneAccess))
        {
            if (_subscribedPhoneAccess is not null)
                _subscribedPhoneAccess.AvailabilityChanged -= OnPhoneAvailabilityChanged;
            if (access is not null)
                access.AvailabilityChanged += OnPhoneAvailabilityChanged;
            _subscribedPhoneAccess = access;
        }

        var phones = access?.AvailablePhones() ?? [];
        var wanted = new List<FileSourceOption> { FileSourceOption.ThisPc };
        wanted.AddRange(phones
            .OrderBy(phone => phone.DisplayName ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .Select(phone => new FileSourceOption(phone.ClientId, phone.DisplayName)));

        if (wanted.SequenceEqual(Sources))
            return;

        var selectedId = SelectedSource?.ClientId;
        _suppressSourceSwitch = true;
        try
        {
            Sources.Clear();
            foreach (var option in wanted)
                Sources.Add(option);
            SelectedSource = Sources.FirstOrDefault(option => option.ClientId == selectedId) ?? Sources[0];
        }
        finally
        {
            _suppressSourceSwitch = false;
        }

        OnPropertyChanged(nameof(HasPhoneSources));
        SyncTreeWithSources();

        // The phone being browsed is no longer in the list: its Disconnected handler normally gets
        // here first, but a phone that was UNPAIRED while connected is gone from the list too.
        if (IsPhoneSource && SelectedSource?.ClientId is null)
        {
            ReturnToThisPc();
            SetStatus(() => LocalizationService.Instance["FileTransfer_PhoneDisconnected"]);
            _ = LoadRemoteRootsAsync();
        }
    }

    /// <summary>
    /// Set while the selection is changed BY this view model — a list rebuild, or falling back to This
    /// PC — so the change is not mistaken for the person picking a source.
    /// </summary>
    private bool _suppressSourceSwitch;

    /// <summary>Whether any phone is listed, so the picker can explain itself when none is.</summary>
    public bool HasPhoneSources => Sources.Count > 1;

    private void NotifySourceDependentCommands()
    {
        UploadCommand.NotifyCanExecuteChanged();
        UploadFolderCommand.NotifyCanExecuteChanged();
        DownloadCommand.NotifyCanExecuteChanged();
        DownloadFolderCommand.NotifyCanExecuteChanged();
        VerifyHashCommand.NotifyCanExecuteChanged();
        SearchCommand.NotifyCanExecuteChanged();
        LoadVolumesCommand.NotifyCanExecuteChanged();
        ShowPropertiesCommand.NotifyCanExecuteChanged();
        DeleteRemoteCommand.NotifyCanExecuteChanged();
        StartRenameCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        CopySelectionCommand.NotifyCanExecuteChanged();
        CutSelectionCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        PinCurrentFolderCommand.NotifyCanExecuteChanged();
        RemoveCurrentRootCommand.NotifyCanExecuteChanged();
    }

    // ─── Roots ────────────────────────────────────────────────────────────────

    public ObservableCollection<FileSharedRoot> RemoteRoots { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCurrentRootCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    [NotifyPropertyChangedFor(nameof(RemoteRootHint))]
    private FileSharedRoot? _selectedRemoteRoot;

    partial void OnSelectedRemoteRootChanged(FileSharedRoot? value)
    {
        ClearSearch();
        if (value is null)
        {
            RemoteEntries.Clear();
            _rawEntries.Clear();
            RemotePath = "/";
            RebuildBreadcrumbs();
            return;
        }

        // A tree row (or a breadcrumb on another shared folder) asks for a folder inside it, not its top.
        RemotePath = TakePendingPath(value.RootId);
        _ = BrowseRemoteAsync();
    }

    public string RemoteRootHint => SelectedRemoteRoot switch
    {
        null => LocalizationService.Instance["FileTransfer_HintNoneSelected"],
        { IsWritable: true } root => string.Format(LocalizationService.Instance["FileTransfer_HintWritableFormat"], root.DisplayName),
        { } root => string.Format(LocalizationService.Instance["FileTransfer_HintReadOnlyFormat"], root.DisplayName),
    };

    private async Task InitializeAsync()
    {
        RefreshSources();
        if (IsSourceConnected)
            await LoadRemoteRootsAsync();
    }

    [RelayCommand]
    private async Task LoadRemoteRootsAsync()
    {
        // The reload button also refreshes the Source picker, so a phone that connected while this
        // screen was open can be found without leaving it.
        RefreshSources();

        if (!IsSourceConnected)
            return;

        var client = _client;
        try
        {
            IsLoading = true;
            StatusText = string.Empty;
            HasBrowseError = false;
            var roots = await client.ListRemoteRootsAsync(CancellationToken.None);
            if (!ReferenceEquals(client, _client))
                return; // The source changed while this was in flight; its answer is for a screen that is gone.
            RefreshCapabilityFlags();
            _pcRootPathsStale = true;
            var previousRootId = SelectedRemoteRoot?.RootId;
            RemoteRoots.Clear();
            foreach (var root in roots.OrderBy(root => root.DisplayName))
                RemoteRoots.Add(root);

            SelectedRemoteRoot = TakePendingRoot(RemoteRoots)
                ?? RemoteRoots.FirstOrDefault(root => root.RootId == previousRootId)
                ?? RemoteRoots.FirstOrDefault(root => root.IsWritable)
                ?? RemoteRoots.FirstOrDefault();

            if (SelectedRemoteRoot is null)
            {
                // A phone with nothing shared is the one case with a precise fix, and it is on the
                // phone: say where (RemEx-xt0af).
                SetStatus(() => LocalizationService.Instance[
                    IsPhoneSource ? "FileTransfer_PhoneNoSharedFolders" : "FileTransfer_NoSharedFolders"]);
            }
        }
        catch (Exception ex) when (!ReferenceEquals(client, _client))
        {
            // The error state replaces the listing, so a superseded source's failure must not reach it.
            _logger.LogDebug(ex, "Listing the shared folders failed for a source that is no longer selected");
        }
        catch (Exception ex) when (IsPhoneSource)
        {
            _logger.LogWarning(ex, "Listing the phone's shared folders failed");
            ShowPhoneFailure(ex);
            HasBrowseError = true;
        }
        catch (FileTransferHostException ex)
        {
            _logger.LogWarning(ex, "Listing the shared folders failed - the host refused it");
            // The host answers these with copy a user can act on, so show it verbatim.
            StatusText = ex.HostMessage;
            HasBrowseError = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Listing the shared folders failed");
            SetStatus(() => LocalizationService.Instance["FileTransfer_SharedFoldersUnavailableFormat"]);
            HasBrowseError = true;
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ─── Browse + sort ─────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NavigateRemoteUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(PinCurrentFolderCommand))]
    [NotifyPropertyChangedFor(nameof(CanNavigateRemoteUp))]
    private string _remotePath = "/";

    public ObservableCollection<FileEntry> RemoteEntries { get; } = new();

    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = new();

    [ObservableProperty]
    private FileSortField _sortField = FileSortField.Name;

    [ObservableProperty]
    private bool _sortDescending;

    partial void OnSortFieldChanged(FileSortField value) => RebuildEntryDisplay();

    partial void OnSortDescendingChanged(bool value) => RebuildEntryDisplay();

    // ─── View mode (details list / resizable icon grid) ───

    /// <summary>When true, files render as a resizable icon grid instead of a details list.</summary>
    [ObservableProperty]
    private bool _isIconView;

    /// <summary>Icon tile edge length (px) for the icon view, driven by the size slider.</summary>
    [ObservableProperty]
    private double _iconSize = 96;

    [RelayCommand]
    private void ToggleViewMode() => IsIconView = !IsIconView;

    [RelayCommand]
    private void SortBy(string field)
    {
        var requested = field switch
        {
            "size" => FileSortField.Size,
            "date" => FileSortField.Modified,
            _ => FileSortField.Name,
        };

        // Tapping the active field toggles direction; a new field resets to ascending.
        if (requested == SortField)
            SortDescending = !SortDescending;
        else
        {
            SortDescending = false;
            SortField = requested;
        }
    }

    [RelayCommand]
    private async Task BrowseRemoteAsync()
    {
        ClearSelection();

        if (SelectedRemoteRoot is null)
        {
            await LoadRemoteRootsAsync();
            if (SelectedRemoteRoot is null)
                return;
        }

        var client = _client;
        var request = ++_browseRequest;
        bool IsCurrent() => request == _browseRequest && ReferenceEquals(client, _client);
        try
        {
            IsLoading = true;
            StatusText = string.Empty;
            HasBrowseError = false;
            var entries = await client.BrowseRemoteAsync(SelectedRemoteRoot.RootId, RemotePath, CancellationToken.None);
            if (!IsCurrent())
                return; // A newer folder or another source was asked for meanwhile.
            _rawEntries.Clear();
            if (RemotePath != "/" && RemotePath != "\\")
                _rawEntries.Add(new FileEntry { Name = "..", IsDirectory = true });
            _rawEntries.AddRange(entries);
            RebuildEntryDisplay();
            RebuildBreadcrumbs();
            AfterBrowse();
        }
        catch (Exception ex) when (!IsCurrent())
        {
            _logger.LogDebug(ex, "A superseded browse failed");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Browsing the connected device failed");
            if (IsPhoneSource)
                ShowPhoneFailure(ex);
            else
                SetStatus(() => LocalizationService.Instance["FileTransfer_BrowseErrorFormat"]);
            HasBrowseError = true;
        }
        finally
        {
            if (request == _browseRequest)
                IsLoading = false;
        }
    }

    private void RebuildEntryDisplay()
    {
        var sorted = SortEntries(_rawEntries, SortField, SortDescending);
        RemoteEntries.Clear();
        foreach (var entry in sorted)
            RemoteEntries.Add(entry);
    }

    private void RebuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        var rootLabel = SelectedRemoteRoot?.DisplayName ?? LocalizationService.Instance["FileTransfer_BreadcrumbRoot"];
        foreach (var segment in BuildBreadcrumbSegments(RemotePath, rootLabel))
            Breadcrumbs.Add(segment);
    }

    [RelayCommand]
    private void NavigateBreadcrumb(BreadcrumbSegment segment)
    {
        if (segment is null || segment.Path == RemotePath)
            return;
        RemotePath = segment.Path;
        _ = BrowseRemoteAsync();
    }

    [RelayCommand]
    private void NavigateRemoteEntry(FileEntry entry)
    {
        if (entry is null || !entry.IsDirectory) return;
        RemotePath = entry.Name == ".."
            ? GetParentRemotePath(RemotePath)
            : CombineRemotePath(RemotePath, entry.Name);
        _ = BrowseRemoteAsync();
    }

    [RelayCommand(CanExecute = nameof(CanNavigateRemoteUp))]
    private void NavigateRemoteUp()
    {
        if (!CanNavigateRemoteUp) return;
        RemotePath = GetParentRemotePath(RemotePath);
        _ = BrowseRemoteAsync();
    }

    [RelayCommand(CanExecute = nameof(CanOpenRemoteSelection))]
    private void OpenSelectedRemote()
    {
        if (SelectedRemoteEntry is not null)
            NavigateRemoteEntry(SelectedRemoteEntry);
    }

    public bool CanNavigateRemoteUp => RemotePath != "/" && RemotePath != "\\";

    public bool CanOpenRemoteSelection => SelectedRemoteEntry?.IsDirectory == true;

    // ─── Selection ─────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSelectedRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartRenameCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyHashCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(CutSelectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowPropertiesCommand))]
    [NotifyPropertyChangedFor(nameof(CanOpenRemoteSelection))]
    private FileEntry? _selectedRemoteEntry;

    private List<FileEntry> _selectedEntries = new();
    public IReadOnlyList<FileEntry> SelectedEntries => _selectedEntries;

    /// <summary>Number of currently-selected real entries (excludes "..").</summary>
    public int SelectionCount => EffectiveSelection().Count;

    public bool HasMultiSelection => SelectionCount > 1;

    public void SetSelectedEntries(IEnumerable<FileEntry> entries)
    {
        _selectedEntries = entries.Where(e => e.Name != "..").ToList();
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(HasMultiSelection));
        DeleteRemoteCommand.NotifyCanExecuteChanged();
        CopySelectionCommand.NotifyCanExecuteChanged();
        CutSelectionCommand.NotifyCanExecuteChanged();
    }

    private void ClearSelection()
    {
        _selectedEntries = new();
        SelectedRemoteEntry = null;
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(HasMultiSelection));
        DeleteRemoteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Returns the effective set of entries a batch op should act on: the multi-selection when
    /// present, otherwise the single highlighted entry. Always excludes the "up" placeholder.</summary>
    private List<FileEntry> EffectiveSelection()
    {
        if (_selectedEntries.Count > 0)
            return _selectedEntries.Where(e => e.Name != "..").ToList();
        return SelectedRemoteEntry is { Name: not ".." } e ? new List<FileEntry> { e } : new List<FileEntry>();
    }

    [RelayCommand]
    private void SelectAll() => SelectAllEntries?.Invoke();

    // ─── Search ────────────────────────────────────────────────────────────────

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSearchResults))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyFolder))]
    [NotifyPropertyChangedFor(nameof(ShowNoSearchResults))]
    [NotifyPropertyChangedFor(nameof(ShowBrowseError), nameof(ShowListing))]
    private bool _isSearchActive;

    [ObservableProperty]
    private bool _searchTruncated;

    public ObservableCollection<FileSearchEntry> SearchResults { get; } = new();

    public bool ShowSearchResults => IsSearchActive;

    /// <summary>True when the current folder is genuinely empty, rather than still arriving.</summary>
    /// <remarks>
    /// The <c>IsLoading</c> term is not defensive padding — without it this flashes "this
    /// folder is empty" on every navigation, in the gap before the listing arrives, which looks
    /// exactly like a bug to the user. (RemEx-n69m.)
    /// </remarks>
    public bool ShowEmptyFolder => !IsLoading && !ShowSearchResults && !HasBrowseError && RemoteEntries.Count == 0;

    /// <summary>
    /// The last listing of the shared folders or of a folder failed, and <see cref="StatusText"/> says
    /// why. Without it a failed browse showed "This folder is empty." (RemEx-a17sh.5).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyFolder), nameof(ShowBrowseError), nameof(ShowListing))]
    private bool _hasBrowseError;

    public bool ShowBrowseError => HasBrowseError && !IsLoading && !ShowSearchResults;

    /// <summary>The folder's entries, hidden while a failure is shown so a stale listing is not taken for this folder.</summary>
    public bool ShowListing => !ShowSearchResults && !HasBrowseError;

    /// <summary>True when a search finished and matched nothing.</summary>
    public bool ShowNoSearchResults => !IsLoading && ShowSearchResults && SearchResults.Count == 0;

    /// <summary>
    /// Set only while <see cref="ClearSearch"/> resets <see cref="SearchQuery"/> to empty. Clearing
    /// the query raises this view model's own change callback, which would call back into
    /// <see cref="ClearSearch"/> and run the teardown twice; the flag makes that callback a no-op.
    /// All three call sites run on the UI thread, so a plain field is sufficient here.
    /// </summary>
    private bool _isClearingSearch;

    partial void OnSearchQueryChanged(string value)
    {
        if (_isClearingSearch)
            return;

        // Debounced live search; empty query clears back to the folder view.
        _searchCts?.Cancel();
        if (string.IsNullOrWhiteSpace(value) || !SupportsSearch || SelectedRemoteRoot is null)
        {
            ClearSearch();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = RunSearchDebouncedAsync(value, cts.Token);
    }

    private async Task RunSearchDebouncedAsync(string query, CancellationToken ct)
    {
        try
        {
            await Task.Delay(300, ct);
            await RunSearchAsync(query, ct);
        }
        catch (OperationCanceledException) { /* superseded by a newer keystroke */ }
    }

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        if (!string.IsNullOrWhiteSpace(SearchQuery))
            await RunSearchAsync(SearchQuery, CancellationToken.None);
    }

    private bool CanSearch() => SupportsSearch && IsSourceConnected && SelectedRemoteRoot is not null;

    private async Task RunSearchAsync(string query, CancellationToken ct)
    {
        if (SelectedRemoteRoot is null)
            return;

        try
        {
            IsSearchActive = true;
            IsLoading = true;
            var (entries, truncated) = await _client.SearchRemoteAsync(
                SelectedRemoteRoot.RootId, RelativeCurrentFolder(), query, FileTransferLimits.SearchMaxResults, ct);
            SearchResults.Clear();
            foreach (var entry in entries)
                SearchResults.Add(entry);
            SearchTruncated = truncated;
            var found = SearchResults.Count;
            SetStatus(() => truncated
                ? string.Format(LocalizationService.Instance["FileTransfer_SearchTruncatedFormat"], found)
                : string.Format(LocalizationService.Instance["FileTransfer_SearchResultsFormat"], found));
        }
        catch (OperationCanceledException) { /* the user navigated away or started another search; superseding one is normal */ }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Searching the connected device failed");
            if (IsPhoneSource)
                ShowPhoneFailure(ex);
            else
                SetStatus(() => LocalizationService.Instance["FileTransfer_SearchFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ClearSearch()
    {
        _searchCts?.Cancel();
        _searchCts = null;
        if (SearchQuery.Length != 0)
        {
            _isClearingSearch = true;
            try
            {
                SearchQuery = string.Empty;
            }
            finally
            {
                _isClearingSearch = false;
            }
        }
        IsSearchActive = false;
        SearchTruncated = false;
        SearchResults.Clear();
    }

    /// <summary>Navigates the folder view to the directory that contains a search hit, and highlights a file hit there.</summary>
    [RelayCommand]
    private async Task OpenSearchResultAsync(FileSearchEntry entry)
    {
        if (entry is null) return;
        var containerRelative = entry.IsDirectory
            ? entry.RelativePath
            : GetParentRemotePath("/" + entry.RelativePath.Replace('\\', '/'));
        ClearSearch();
        RemotePath = string.IsNullOrWhiteSpace(containerRelative) ? "/" : "/" + containerRelative.TrimStart('/');
        await BrowseRemoteAsync();
        if (!entry.IsDirectory)
            SelectedRemoteEntry = RemoteEntries.FirstOrDefault(e => e.Name == entry.Name);
    }

    // ─── Upload / Download / Send (queued) ─────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyFolder))]
    [NotifyPropertyChangedFor(nameof(ShowNoSearchResults))]
    [NotifyPropertyChangedFor(nameof(ShowBrowseError))]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// How to rebuild <see cref="StatusText"/> in the current language, or null when the line holds
    /// text that is not ours to translate (a host message, or nothing).
    /// </summary>
    /// <remarks>
    /// A LANGUAGE SWITCH USED TO LEAVE THIS LINE IN THE OLD LANGUAGE (sweep D7). Every message was
    /// formatted once, into a frozen string, so "Renaming report.pdf…" stayed in English after the
    /// user picked Español until the next operation happened to overwrite it. The repo rule is that no
    /// UI-bound property holds a pre-formatted string; this keeps the recipe instead and replays it on
    /// <see cref="OnLocaleChanged"/>. Anything the recipe reads that can change afterwards (the
    /// selected item, a list count) is copied into a local first, so a replay re-words the SAME
    /// message rather than describing whatever is selected now.
    /// </remarks>
    private Func<string>? _statusRenderer;
    private bool _renderingStatus;

    /// <summary>Shows a localized status message and remembers how to re-word it.</summary>
    internal void SetStatus(Func<string> render)
    {
        _statusRenderer = render;
        RenderStatus();
    }

    private void RenderStatus()
    {
        if (_statusRenderer is not { } render) return;
        _renderingStatus = true;
        try
        {
            StatusText = render();
        }
        finally
        {
            _renderingStatus = false;
        }
    }

    // A direct assignment (a host's own message, or clearing the line) is not ours to re-word, so it
    // drops the recipe. Without this a language switch would bring back an older message over it.
    partial void OnStatusTextChanged(string value)
    {
        if (!_renderingStatus)
            _statusRenderer = null;
    }

    [RelayCommand(CanExecute = nameof(CanUpload))]
    private async Task UploadAsync()
    {
        if (SelectedRemoteRoot is null) return;
        await PickAndEnqueueUploadsAsync(FileTransferQueueKind.Upload);
    }

    // SendFileAsync REMOVED with its button (RemEx-74kfg). It was UploadAsync with a different queue
    // label: same picker, same PickAndEnqueueUploadsAsync, same upload into the host's own shared root
    // over loopback. Nothing was ever offered to a phone, and when the picked file already lived in a
    // shared root the host opened that same path for write while the client held it for read, failing
    // the transfer with a sharing violation that named a local file.
    //
    // THAT COMMENT USED TO SAY DRAG-AND-DROP STILL REACHED THIS, VIA DropZoneResolver's UPPER ZONE.
    // It did not (RemEx-bkmn9). DropZoneResolver was written for a two-zone drop surface that was
    // never built: FileTransferView.OnDrop enqueues Upload unconditionally and never called it, so
    // the class had no caller outside its own tests. It is deleted, and with it the last thing that
    // could produce a SendToPhone queue item.
    //
    // FileTransferQueueKind.SendToPhone is therefore UNREACHABLE at runtime today. It is kept rather
    // than deleted because RemEx-uov9y (the PC-to-phone command channel) is open and is what would
    // give it a real meaning; removing it now would churn the enum, its label and nine locale files
    // to put them all back. Nothing should resolve to it until something can actually send.

    private async Task PickAndEnqueueUploadsAsync(FileTransferQueueKind kind)
    {
        if (PickUploadFileAsync is null)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_PickerUnavailable"]);
            return;
        }

        var files = await PickUploadFileAsync(new FilePickerOpenOptions
        {
            Title = LocalizationService.Instance["FileTransfer_PickerTitle"],
            AllowMultiple = true,
        });

        if (files.Count == 0)
            return;

        var localPaths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();

        if (localPaths.Count == 0)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_LocalPathUnavailable"]);
            return;
        }

        EnqueueUploads(localPaths, kind);
    }

    private bool CanUpload() => SelectedRemoteRoot is { IsWritable: true } && IsSourceConnected;

    /// <summary>
    /// Folder upload needs mkdir on the destination, which a phone is sent from the PC only while it
    /// allows changes (RemEx-fgmne). Individual files upload either way.
    /// </summary>
    private bool CanUploadFolder() => CanChangeFiles && CanUpload();

    /// <summary>Enqueues an upload of each local file into the current remote folder. Shared by the
    /// upload button and drag-drop from the desktop. The send-to-device button was removed with
    /// RemEx-74kfg and nothing has replaced it, so <c>kind</c> is always Upload today (RemEx-bkmn9).</summary>
    public void EnqueueUploads(IEnumerable<string> localPaths, FileTransferQueueKind kind = FileTransferQueueKind.Upload)
    {
        var root = SelectedRemoteRoot;
        if (root is not { IsWritable: true })
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_DropTargetReadOnly"]);
            return;
        }

        var targetFolder = RemotePath;
        var client = _client;
        var phoneId = SelectedPhoneId;
        foreach (var localPath in localPaths)
        {
            if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
                continue;

            var fileName = Path.GetFileName(localPath);
            var remoteFile = CombineRemotePath(targetFolder, fileName);
            var remoteDirectory = ToRootRelative(targetFolder);

            // A PHONE'S BYTES ARE MOVED BY THE HOST (RemEx-xt0af): they ride the phone's own file
            // channel, which only the host can reach. The PC's own host keeps its existing path.
            var item = TransferQueue.Enqueue(kind, fileName, (progress, ct) => phoneId is null
                ? client.UploadAsync(localPath, root.RootId, remoteFile, progress, ct)
                : RequirePhoneTransfers().UploadAsync(phoneId, localPath, root.RootId, remoteDirectory, progress, ct));

            // Refresh the folder if the completed upload landed in the folder currently on screen.
            item.Completion.Task.ContinueWith(_ =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (item.State == TransferState.Done
                        && SelectedRemoteRoot?.RootId == root.RootId
                        && RemotePath == targetFolder)
                    {
                        _ = BrowseRemoteAsync();
                    }
                }));
        }

        SetStatus(() => LocalizationService.Instance["FileTransfer_QueuedForUpload"]);
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        if (SelectedRemoteEntry is null || SelectedRemoteEntry.IsDirectory || SelectedRemoteRoot is null) return;

        if (PickDownloadDestinationAsync is null)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_SaveDialogUnavailable"]);
            return;
        }

        var destination = await PickDownloadDestinationAsync(new FilePickerSaveOptions
        {
            Title = LocalizationService.Instance["FileTransfer_SavePickerTitle"],
            SuggestedFileName = SelectedRemoteEntry.Name,
            ShowOverwritePrompt = true,
        });

        if (destination is null)
            return;

        var localFile = destination.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localFile))
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_SavePathUnavailable"]);
            return;
        }

        var root = SelectedRemoteRoot;
        var fileName = SelectedRemoteEntry.Name;
        var remoteFile = CombineRemotePath(RemotePath, fileName);
        TransferQueue.Enqueue(FileTransferQueueKind.Download, fileName, DownloadWork(root.RootId, remoteFile, localFile!), localFile);
        SetStatus(() => LocalizationService.Instance["FileTransfer_QueuedForDownload"]);
    }

    /// <summary>
    /// The queue work for downloading one file from the CURRENT source, captured now so a later source
    /// switch cannot redirect a transfer that was already queued (RemEx-xt0af).
    /// </summary>
    private Func<IProgress<TransferProgress>, CancellationToken, Task> DownloadWork(
        string rootId, string remotePath, string localPath)
    {
        var client = _client;
        var phoneId = SelectedPhoneId;
        return (progress, ct) => phoneId is null
            ? client.DownloadAsync(rootId, remotePath, localPath, progress, ct)
            : RequirePhoneTransfers().DownloadAsync(phoneId, rootId, remotePath, localPath, progress, ct);
    }

    /// <summary>The host's phone transfer engine, or the phone-gone failure when there is none.</summary>
    private IPhoneFileTransfers RequirePhoneTransfers() =>
        _resolvePhoneTransfers() ?? throw new PhoneNotConnectedException();

    /// <summary>A folder path from the breadcrumb form ("/a/b") to the root-relative form ("a/b").</summary>
    private static string ToRootRelative(string remotePath) =>
        remotePath is "/" or "\\" or "" ? string.Empty : remotePath.Replace('\\', '/').Trim('/');

    // ─── Folder transfer (RemEx-q3twg) ─────────────────────────────────────────
    //
    // Both directions end in the SAME per-file queue items an individual transfer produces. The only
    // difference is where the list of files comes from: the host's paged manifest going down, a local
    // directory walk going up. Nothing below owns bytes, progress, resume or conflicts — that all stays
    // with the queue, which is the entire reason a folder transfer is cheap to have.

    /// <summary>
    /// Downloads the selected remote FOLDER: pages the host's manifest, recreates the directory shape
    /// locally, then enqueues one ordinary download per file.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDownloadFolder))]
    private async Task DownloadFolderAsync()
    {
        var root = SelectedRemoteRoot;
        var entry = SelectedRemoteEntry;
        if (root is null || entry is not { IsDirectory: true })
            return;

        if (PickLocalFolderAsync is null)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_PickerUnavailable"]);
            return;
        }

        var chosen = await PickLocalFolderAsync(new FolderPickerOpenOptions
        {
            Title = LocalizationService.Instance["FileTransfer_FolderDownloadPickerTitle"],
            AllowMultiple = false,
        });

        var destinationRoot = chosen.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(destinationRoot))
            return;

        // The picked folder is the PARENT: a folder named "photos" lands as <chosen>/photos, matching
        // what every file manager does on a drag-drop and keeping two downloads of different folders
        // from merging into one another.
        var localRoot = Path.Combine(destinationRoot!, SanitizeLocalName(entry.Name));
        var remoteFolder = CombineRemotePath(RemotePath, entry.Name);

        RemoteSubtree subtree;
        IsLoading = true;
        SetStatus(() => LocalizationService.Instance["FileTransfer_FolderScanning"]);
        try
        {
            subtree = await _client.EnumerateRemoteSubtreeAsync(root.RootId, remoteFolder, null, CancellationToken.None);
        }
        catch (Exception ex)
        {
            var reason = ex.Message;
            SetStatus(() => string.Format(
                CultureInfo.CurrentCulture, LocalizationService.Instance["FileTransfer_FolderScanFailed"], reason));
            return;
        }
        finally
        {
            IsLoading = false;
        }

        var queued = EnqueueSubtreeDownloads(root, subtree, localRoot);
        if (queued == 0)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_FolderEmpty"]);
            return;
        }

        // A truncated manifest means the host stopped describing the folder, so what was just queued is
        // NOT the folder. Saying so is the whole point — silently transferring a prefix looks identical
        // to success right up until something is missing.
        var truncatedManifest = subtree.Truncated;
        SetStatus(() => truncatedManifest
            ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance["FileTransfer_FolderQueuedTruncated"], queued)
            : string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance["FileTransfer_FolderQueuedForDownload"], queued));
    }

    private bool CanDownloadFolder()
        => SupportsFolderTransfer && SelectedRemoteEntry is { IsDirectory: true } && SelectedRemoteRoot is not null && IsSourceConnected;

    /// <summary>
    /// Creates the local directory shape and enqueues one download per file. Returns how many transfers
    /// were queued.
    /// </summary>
    internal int EnqueueSubtreeDownloads(FileSharedRoot root, RemoteSubtree subtree, string localRoot)
    {
        // Directories are created up front, empty ones included. Leaving them to the file downloads
        // would quietly drop every empty folder — the one part of the shape no file can imply.
        foreach (var directory in subtree.Entries.Where(candidate => candidate.IsDirectory))
        {
            if (!LocalDownloadPath.TryResolve(localRoot, subtree.ToDestinationRelative(directory), out var localDirectory)
                || localDirectory is null)
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(localDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be made will fail its own files' downloads with a real message;
                // aborting the whole fan-out here would lose the ones that are fine.
            }
        }

        var queued = 0;
        foreach (var file in subtree.Files)
        {
            // THE REMOTE SIDE'S PATHS ARE INPUT, NOT TRUTH — and since RemEx-xt0af the remote side can
            // be a phone. LocalDownloadPath refuses anything that would land outside localRoot.
            if (!LocalDownloadPath.TryResolve(localRoot, subtree.ToDestinationRelative(file), out var localPath)
                || localPath is null)
            {
                continue;
            }

            var parent = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrEmpty(parent))
            {
                try
                {
                    Directory.CreateDirectory(parent);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }

            TransferQueue.Enqueue(
                FileTransferQueueKind.Download, Path.GetFileName(localPath), DownloadWork(root.RootId, file.RelativePath, localPath), localPath);
            queued++;
        }

        return queued;
    }

    /// <summary>
    /// Uploads a local FOLDER into the current remote folder. No manifest is involved — the tree is
    /// right here, so the client walks it directly and enqueues the same per-file uploads.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUploadFolder))]
    private async Task UploadFolderAsync()
    {
        var root = SelectedRemoteRoot;
        if (root is not { IsWritable: true })
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_DropTargetReadOnly"]);
            return;
        }

        if (PickLocalFolderAsync is null)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_PickerUnavailable"]);
            return;
        }

        var chosen = await PickLocalFolderAsync(new FolderPickerOpenOptions
        {
            Title = LocalizationService.Instance["FileTransfer_FolderUploadPickerTitle"],
            AllowMultiple = false,
        });

        var localRoot = chosen.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localRoot) || !Directory.Exists(localRoot))
            return;

        await EnqueueFolderUploadAsync(localRoot!, FileTransferQueueKind.Upload);
    }

    internal sealed record LocalFolderScan(List<string> Files, List<string> Directories, bool TooLarge);

    internal Func<string, LocalFolderScan> ScanLocalFolder { get; set; } =
        localRoot => ScanLocalFolderTree(localRoot, FileTransferLimits.ManifestMaxTotalEntries);

    /// <summary>
    /// Walks <paramref name="localRoot"/> once for both its files and its folders. Empty folders are kept on purpose:
    /// a file list cannot imply them, and losing them silently is the same shape of bug the download side calls out.
    /// </summary>
    internal static LocalFolderScan ScanLocalFolderTree(string localRoot, int maxFiles)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            // Symlinked directories are not followed, for the same reason the host does not follow
            // them: one loop turns a folder upload into an unbounded one.
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        var entries = new FileSystemEnumerable<(string Path, bool IsDirectory)>(
            localRoot, (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.IsDirectory), options);

        List<string> files = [];
        List<string> directories = [];
        foreach (var (path, isDirectory) in entries)
        {
            if (isDirectory)
                directories.Add(path);
            else
            {
                files.Add(path);
                if (files.Count > maxFiles)
                    return new LocalFolderScan(files, directories, TooLarge: true);
            }
        }
        return new LocalFolderScan(files, directories, TooLarge: false);
    }

    /// <summary>
    /// Enqueues an upload of every file under <paramref name="localRoot"/>, preserving the folder shape
    /// under the current remote folder. Shared by the upload-folder button and folder drag-drop.
    /// </summary>
    public async Task EnqueueFolderUploadAsync(string localRoot, FileTransferQueueKind kind = FileTransferQueueKind.Upload)
    {
        // A folder dropped onto a phone's folder: the folders have to be made on the phone first, which
        // the phone allows only while its owner has turned on "Let your PC change files" (RemEx-fgmne).
        // Said plainly rather than queueing files that fail.
        if (!CanChangeFiles)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_PhoneFolderUploadUnavailable"]);
            return;
        }

        var root = SelectedRemoteRoot;
        if (root is not { IsWritable: true })
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_DropTargetReadOnly"]);
            return;
        }

        // The destination is read before the walk: the user can open another folder or source while it runs.
        var remotePath = RemotePath;
        var client = _client;
        var phoneId = SelectedPhoneId;

        LocalFolderScan scan;
        try
        {
            var scanFolder = ScanLocalFolder;
            // Off the UI thread: a big or slow folder used to freeze the window for the whole walk. The
            // continuation still comes back here, so the status below is set on the UI thread.
            scan = await Task.Run(() => scanFolder(localRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var reason = ex.Message;
            SetStatus(() => string.Format(
                CultureInfo.CurrentCulture, LocalizationService.Instance["FileTransfer_FolderScanFailed"], reason));
            return;
        }

        if (scan.TooLarge)
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_FolderTooLarge"]);
            return;
        }
        var localFiles = scan.Files;

        var folderName = SanitizeLocalName(new DirectoryInfo(localRoot).Name);
        var targetFolder = CombineRemotePath(remotePath, folderName);

        // THE REMOTE DIRECTORIES HAVE TO EXIST BEFORE THE FIRST FILE IS ENQUEUED, and nothing else
        // creates them. The download direction says so out loud - EnqueueSubtreeDownloads calls
        // Directory.CreateDirectory for every entry - but the upload direction had no counterpart,
        // and the two hosts disagree about whether that matters. The PC host creates the parent on
        // write (FileTransferService.EnsureParentDirectory), so a PC destination hid this; the
        // Android host resolves the parent and refuses when it is missing
        // (AndroidFileTransferHost.handleTransferStart, FileHostHandler at the v3 path), so a phone
        // destination failed EVERY file in the folder. Uploading a folder to a phone could not work
        // at all. (RemEx-0xves)
        if (!await EnsureRemoteFolderShapeAsync(client, root, targetFolder, localRoot, scan.Directories, localFiles))
            return;

        var queued = 0;

        foreach (var localPath in localFiles)
        {
            var relative = Path.GetRelativePath(localRoot, localPath).Replace('\\', '/');
            var remoteFile = CombineRemotePath(targetFolder, relative);

            // A PHONE'S BYTES ARE MOVED BY THE HOST, same as a single-file upload (RemEx-xt0af,
            // RemEx-fgmne): they ride the phone's own file channel, which only the host can reach, and
            // that call names the DESTINATION FOLDER rather than the file's own path.
            var slash = relative.LastIndexOf('/');
            var remoteDirectory = ToRootRelative(
                slash < 0 ? targetFolder : CombineRemotePath(targetFolder, relative[..slash]));
            TransferQueue.Enqueue(kind, Path.GetFileName(localPath), (progress, ct) => phoneId is null
                ? client.UploadAsync(localPath, root.RootId, remoteFile, progress, ct)
                : RequirePhoneTransfers().UploadAsync(phoneId, localPath, root.RootId, remoteDirectory, progress, ct));
            queued++;
        }

        SetStatus(() => queued == 0
            ? LocalizationService.Instance["FileTransfer_FolderEmpty"]
            : string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance["FileTransfer_FolderQueuedForUpload"], queued));
    }

    /// <summary>
    /// Creates <paramref name="targetFolder"/> and every subdirectory the upload will write into.
    /// Returns false when the shape could not be made, in which case nothing is enqueued.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SHALLOWEST FIRST. mkdir names a parent and a child, so a nested folder cannot be created
    /// before the folder above it; ordering by depth is what makes one pass enough.
    /// </para>
    /// <para>
    /// AN EXISTING FOLDER IS NOT AN ERROR, and it has to be tolerated here rather than avoided.
    /// The hosts refuse a mkdir onto a name that is already taken - that refusal is right for the
    /// New-folder button, which is a user naming something - but uploading into a folder that is
    /// already there is the ordinary case, not a collision. There is no "create if missing" on the
    /// wire and adding one would be a protocol change, so the refusal is absorbed and the upload
    /// proceeds; if the name is a FILE rather than a folder, the per-file transfers fail with the
    /// host's own message, which is more specific than anything guessed here.
    /// </para>
    /// <para>
    /// A failure to reach the host at all is different, and stops the whole thing: enqueuing several
    /// hundred transfers that are all going to fail is precisely the outcome this feature keeps
    /// producing, and it costs the user a queue they then have to clear.
    /// </para>
    /// </remarks>
    private async Task<bool> EnsureRemoteFolderShapeAsync(
        FileTransferClient client, FileSharedRoot root, string targetFolder, string localRoot, IReadOnlyList<string> localDirectories, IReadOnlyList<string> localFiles)
    {
        foreach (var remoteFolder in PlanRemoteFolderCreation(localRoot, localDirectories, localFiles, targetFolder))
        {
            var trimmed = remoteFolder.Trim('/');
            var parent = trimmed.Contains('/') ? trimmed[..trimmed.LastIndexOf('/')] : string.Empty;
            var name = trimmed.Contains('/') ? trimmed[(trimmed.LastIndexOf('/') + 1)..] : trimmed;
            if (name.Length == 0)
                continue;

            try
            {
                await client.MakeDirectoryRemoteAsync(root.RootId, parent, name, CancellationToken.None);
            }
            catch (FileTransferHostException ex)
            {
                // Already there, read-only, or a file in the way. Only the first is benign, and the
                // host does not distinguish them in a way worth branching on - the per-file transfers
                // report the other two accurately.
                _logger.LogDebug(ex, "Creating remote folder {Folder} was refused; continuing.", remoteFolder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Creating remote folder {Folder} failed.", remoteFolder);
                if (IsPhoneSource)
                {
                    // The phone being gone, silent, or not allowing changes has its own plain wording.
                    ShowPhoneFailure(ex);
                    return false;
                }

                var reason = ex.Message;
                SetStatus(() => string.Format(
                    CultureInfo.CurrentCulture, LocalizationService.Instance["FileTransfer_FolderScanFailed"], reason));
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Works out which remote folders a folder upload needs, and in what order to ask for them.
    /// Returns full remote paths, shallowest first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Separated from the sending so it can be tested: the view model itself needs a live client and
    /// connection, and the part with any judgement in it is this one.
    /// </para>
    /// <para>
    /// ORDER IS THE CONTRACT. mkdir names a parent and a child, so <c>a/b/c</c> is unaskable until
    /// <c>a/b</c> exists. Sorting by depth is what lets a single forward pass work regardless of the
    /// order the local walk happened to produce, and the ordinal tiebreak only exists so the sequence
    /// is stable enough to assert on.
    /// </para>
    /// <para>
    /// Both sources are unioned rather than either taken alone. The directory walk is what preserves
    /// EMPTY folders, which no file can imply; the file parents are what survive a directory the walk
    /// could not read but whose files it still reached. Names are compared case-insensitively because
    /// the destinations are Windows and SAF, neither of which would treat two casings as two folders.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string> PlanRemoteFolderCreation(
        string localRoot,
        IEnumerable<string> localDirectories,
        IEnumerable<string> localFiles,
        string targetFolder)
    {
        var relativeDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // EVERY ANCESTOR, not just the folder itself. Neither source is guaranteed to name the whole
        // chain - a walk may skip an unreadable level, and a file only ever names its immediate
        // parent - and mkdir cannot create "2024/may" while "2024" is missing. Adding the ancestors
        // here is what makes the single ordered pass below sufficient.
        void AddWithAncestors(string relative)
        {
            var path = relative.Replace('\\', '/').Trim('/');
            while (path.Length > 0 && path != ".")
            {
                relativeDirectories.Add(path);
                var cut = path.LastIndexOf('/');
                path = cut < 0 ? string.Empty : path[..cut];
            }
        }

        foreach (var directory in localDirectories)
            AddWithAncestors(Path.GetRelativePath(localRoot, directory));

        foreach (var localPath in localFiles)
        {
            var relative = Path.GetRelativePath(localRoot, localPath).Replace('\\', '/').Trim('/');
            var cut = relative.LastIndexOf('/');
            if (cut > 0)
                AddWithAncestors(relative[..cut]);
        }

        return relativeDirectories
            .Select(path => CombineRemotePath(targetFolder, path))
            .Prepend(targetFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path.Trim('/').Count(character => character == '/'))
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Folder name usable as a local directory, falling back when the remote name is not.</summary>
    /// <remarks>
    /// The remote name is input (RemEx-xt0af: it can come from a phone). Separators of BOTH platforms and
    /// the drive colon are replaced, not just this platform's invalid characters, so a name cannot become
    /// a path on either OS; a name that is only dots or spaces falls back.
    /// </remarks>
    internal static string SanitizeLocalName(string name)
    {
        var cleaned = string.Concat(name.Select(c =>
            Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' or ':' ? '_' : c)).Trim(' ', '.');
        if (cleaned.Length > LocalDownloadPath.MaxSegmentLength)
            cleaned = cleaned[..LocalDownloadPath.MaxSegmentLength].TrimEnd(' ', '.');
        return string.IsNullOrEmpty(cleaned) || LocalDownloadPath.ToSafeRelativePath(cleaned) is null ? "folder" : cleaned;
    }

    private bool CanDownload() => SelectedRemoteEntry is { IsDirectory: false } && SelectedRemoteRoot is not null && IsSourceConnected;

    // ─── Delete (single + multi) ────────────────────────────────────────────────

    /// <summary>
    /// Delegate set by the View to display a confirmation dialog.
    /// Parameters: (title, message, confirmButtonText). Returns true if the user confirmed.
    /// </summary>
    public Func<string, string, string, Task<bool>>? OnConfirmationRequested { get; set; }

    [RelayCommand(CanExecute = nameof(CanDeleteRemote))]
    private async Task DeleteRemoteAsync()
    {
        if (SelectedRemoteRoot is null) return;

        var toDelete = EffectiveSelection();
        if (toDelete.Count == 0) return;

        // Remote deletes are permanent — confirm before touching anything (RemEx-07jx).
        var previewNames = string.Join(", ", toDelete.Take(3).Select(e => e.Name))
            + (toDelete.Count > 3 ? "…" : string.Empty);
        // On a phone there is no recycle bin either, and the person should hear that it is THE PHONE'S file
        // that goes (RemEx-fgmne).
        var singleKey = IsPhoneSource ? "Confirm_DeleteRemote_PhoneSingleFormat" : "Confirm_DeleteRemote_SingleFormat";
        var multipleKey = IsPhoneSource ? "Confirm_DeleteRemote_PhoneMultipleFormat" : "Confirm_DeleteRemote_MultipleFormat";
        var message = toDelete.Count == 1
            ? string.Format(LocalizationService.Instance[singleKey], toDelete[0].Name)
            : string.Format(LocalizationService.Instance[multipleKey], toDelete.Count, previewNames);
        if (OnConfirmationRequested is null
            || !await OnConfirmationRequested(
                LocalizationService.Instance["Confirm_DeleteRemote_Title"],
                message,
                LocalizationService.Instance["Confirm_DeleteRemote_Btn"]))
        {
            return;
        }

        try
        {
            IsLoading = true;
            var deleteCount = toDelete.Count;
            var firstName = toDelete[0].Name;
            SetStatus(() => deleteCount == 1
                ? string.Format(LocalizationService.Instance["FileTransfer_DeletingFormat"], firstName)
                : string.Format(LocalizationService.Instance["FileTransfer_DeletingMultipleFormat"], deleteCount));

            foreach (var entry in toDelete)
            {
                var relativePath = CombineRemotePath(RemotePath, entry.Name);
                await _client.DeleteRemoteAsync(SelectedRemoteRoot.RootId, relativePath, CancellationToken.None);
            }

            SetStatus(() => deleteCount == 1
                ? LocalizationService.Instance["FileTransfer_DeleteComplete"]
                : string.Format(LocalizationService.Instance["FileTransfer_DeleteMultipleCompleteFormat"], deleteCount));
            ClearSelection();
            await BrowseRemoteAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Deleting an item on the connected device failed");
            if (IsPhoneSource)
                ShowPhoneChangeFailure(ex);
            else
                SetStatus(() => LocalizationService.Instance["FileTransfer_DeleteFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanDeleteRemote()
    {
        if (!CanChangeFiles || SelectedRemoteRoot is not { CanDelete: true }) return false;
        if (IsRenaming || IsCreatingFolder) return false;
        return EffectiveSelection().Count > 0;
    }

    // ─── Copy / Cut / Paste (v3 copy/move) ──────────────────────────────────────

    public bool HasClipboard => _clipboard.Count > 0;

    [RelayCommand(CanExecute = nameof(CanCopySelection))]
    private void CopySelection() => SetClipboard(isMove: false);

    [RelayCommand(CanExecute = nameof(CanCopySelection))]
    private void CutSelection() => SetClipboard(isMove: true);

    private bool CanCopySelection() =>
        SupportsCopyMove && SelectedRemoteRoot is not null && EffectiveSelection().Count > 0;

    private void SetClipboard(bool isMove)
    {
        if (SelectedRemoteRoot is null) return;
        var selection = EffectiveSelection();
        if (selection.Count == 0) return;

        _clipboard.Clear();
        _clipboard.AddRange(selection);
        _clipboardRootId = SelectedRemoteRoot.RootId;
        _clipboardFolder = RemotePath;
        _clipboardIsMove = isMove;
        OnPropertyChanged(nameof(HasClipboard));
        PasteCommand.NotifyCanExecuteChanged();
        var selectedCount = selection.Count;
        SetStatus(() => isMove
            ? string.Format(LocalizationService.Instance["FileTransfer_CutReadyFormat"], selectedCount)
            : string.Format(LocalizationService.Instance["FileTransfer_CopyReadyFormat"], selectedCount));
    }

    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task PasteAsync()
    {
        if (SelectedRemoteRoot is null || _clipboardRootId is null || _clipboard.Count == 0) return;

        // Copy/move are host-side single-root operations; a cross-root paste isn't supported (plan §1.2).
        if (!string.Equals(_clipboardRootId, SelectedRemoteRoot.RootId, StringComparison.Ordinal))
        {
            SetStatus(() => LocalizationService.Instance["FileTransfer_PasteCrossRoot"]);
            return;
        }

        var rootId = SelectedRemoteRoot.RootId;
        var isMove = _clipboardIsMove;
        var items = _clipboard.ToList();
        var cancelled = false;

        // WHAT THE HOST RENAMED, AND WHAT NOBODY COULD PLACE, BOTH HAVE TO OUTLIVE THE LOOP. The
        // status line is one line and the last write wins, so a "saved as report (2).pdf" set inside
        // the loop is erased a moment later by "Copy complete" — the user is told the paste worked
        // and never told under what name. Collected here and reported once, at the end.
        var renamed = new List<string>();
        var abandoned = new List<string>();

        try
        {
            IsLoading = true;
            var itemCount = items.Count;
            SetStatus(() => isMove
                ? string.Format(LocalizationService.Instance["FileTransfer_MovingFormat"], itemCount)
                : string.Format(LocalizationService.Instance["FileTransfer_CopyingFormat"], itemCount));

            foreach (var entry in items)
            {
                var source = CombineRemotePath(_clipboardFolder, entry.Name);
                var destination = CombineRemotePath(RemotePath, entry.Name);
                if (string.Equals(source, destination, StringComparison.Ordinal))
                    continue; // no-op paste into the same folder

                var (outcome, resolvedName) = await PasteOneAsync(rootId, source, destination, isMove, entry.Name);

                if (!string.IsNullOrWhiteSpace(resolvedName)) renamed.Add(resolvedName);
                if (outcome is PasteItemOutcome.GaveUp) abandoned.Add(entry.Name);
                if (outcome is PasteItemOutcome.Cancelled)
                {
                    cancelled = true;
                    break;
                }
            }

            // THE CLIPBOARD SURVIVES A CANCELLED CUT. Clearing it after the user stopped the paste
            // half way would leave the un-moved items with nowhere to be pasted from, which is a
            // worse outcome than the collision they were trying to avoid.
            if (isMove && !cancelled)
            {
                _clipboard.Clear();
                OnPropertyChanged(nameof(HasClipboard));
                PasteCommand.NotifyCanExecuteChanged();
            }

            await BrowseRemoteAsync();

            // AFTER THE REFRESH, NOT BEFORE, and this was a real defect rather than a tidy-up.
            // BrowseRemoteAsync opens with `StatusText = string.Empty`, so a result written before it
            // is erased milliseconds later and nobody ever sees it — which is why "Copy complete" has
            // never actually appeared on screen. It matters more now than it did: the name the host
            // chose for a "keep both" is something the user CANNOT work out for themselves, and a
            // blanked line is the difference between knowing they have report (2).pdf and believing
            // they have report.pdf.
            //
            // MOST SURPRISING FIRST. Stopping is what the user just did, so it is what they expect to
            // read; an item nobody could place is the thing they would otherwise never learn about;
            // a rename they did ask for still has to name the file they now have. Plain completion
            // is the only one of the four that tells them nothing they did not already know.
            if (cancelled)
                SetStatus(() => LocalizationService.Instance["FileTransfer_ConflictCancelled"]);
            else if (abandoned.Count > 0)
            {
                var gaveUp = string.Join(", ", abandoned);
                SetStatus(() => string.Format(
                    LocalizationService.Instance["FileTransfer_ConflictGaveUpFormat"], gaveUp));
            }
            else if (renamed.Count > 0)
            {
                var savedAs = string.Join(", ", renamed);
                SetStatus(() => string.Format(
                    LocalizationService.Instance["FileTransfer_ConflictSavedAsFormat"], savedAs));
            }
            else
                SetStatus(() => isMove
                    ? LocalizationService.Instance["FileTransfer_MoveComplete"]
                    : LocalizationService.Instance["FileTransfer_CopyComplete"]);
        }
        catch (FileTransferHostException ex)
        {
            _logger.LogWarning(ex, "Pasting the clipboard selection failed - the phone refused it");
            // The phone answers these with copy a user can act on, so show it verbatim.
            StatusText = ex.HostMessage;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pasting the clipboard selection failed");
            if (IsPhoneSource)
                ShowPhoneFailure(ex);
            else
                SetStatus(() => LocalizationService.Instance["FileTransfer_PasteFailedFormat"]);
        }
        finally
        {
            EndConflictPrompt(FileConflictAction.Cancel);
            IsLoading = false;
        }
    }

    /// <summary>How one item's paste ended, as far as the rest of the batch is concerned.</summary>
    private enum PasteItemOutcome
    {
        /// <summary>The host did it, possibly under a name it chose.</summary>
        Done,

        /// <summary>The user declined this one. The batch carries on.</summary>
        Skipped,

        /// <summary>
        /// The round cap ran out before the host would take it. The batch carries on, but the user
        /// is told which item was left behind — SEPARATE FROM <c>Skipped</c> for exactly that
        /// reason: a skip is something they chose and already know about.
        /// </summary>
        GaveUp,

        /// <summary>The user stopped the whole paste. Nothing after this item is attempted.</summary>
        Cancelled,
    }

    /// <summary>
    /// How many requests one item may cost before the paste gives up on it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// **A CAP RATHER THAN A LOOP, because one of the host's codes is genuinely retryable and could
    /// therefore repeat forever.** <c>resolved_name_taken</c> means the host lost a race for the
    /// name it invented, and the honest answer is "ask again" — which works, unless something is
    /// creating names as fast as the host picks them. Without a bound the user is handed the same
    /// prompt indefinitely with no way out but Cancel; with one, the item is reported as left behind
    /// and the batch moves on. Three is enough for a real race and short enough that a pathological
    /// one is over in a moment.
    /// </para>
    /// <para>
    /// IT COUNTS REQUESTS, NOT PROMPTS, and that distinction is the whole reason the loop asks
    /// before it decides whether a retry is left. Counting prompts would show the user a question on
    /// the last round, take their answer, and then discard it unsent — the single worst way to end
    /// this, because the user watched themselves choose and the choice did nothing.
    /// </para>
    /// </remarks>
    private const int ConflictRoundCap = 3;

    /// <summary>Copies or moves one item, asking the user about a collision and retrying with their answer.</summary>
    /// <returns>
    /// How it ended, and the name the host used when it differed from the one that was asked for.
    /// The name is returned rather than written to the status line here: the caller writes that line
    /// once, after the loop, or the last item silently erases what every earlier one reported.
    /// </returns>
    private async Task<(PasteItemOutcome Outcome, string? ResolvedName)> PasteOneAsync(
        string rootId, string source, string destination, bool isMove, string entryName)
    {
        string? resolution = null;

        for (var attempt = 0; attempt < ConflictRoundCap; attempt++)
        {
            // The resolution rides on the request itself; see FileManageRequest.ConflictResolution.
            var outcome = isMove
                ? await _client.MoveRemoteAsync(rootId, source, destination, overwrite: false, resolution, CancellationToken.None)
                : await _client.CopyRemoteAsync(rootId, source, destination, overwrite: false, resolution, CancellationToken.None);

            // THE HOST CHOSE THE NAME, SO THE HOST HAS TO SAY SO. A "keep both" that succeeded
            // silently leaves the user believing they have report.pdf when the file on disk is
            // report (2).pdf — and the PC cannot compute that name itself, because only the host
            // knows what else is in the folder and whether its filesystem is case-sensitive.
            if (outcome.Success)
                return (PasteItemOutcome.Done, outcome.ResolvedName);

            // NEVER ASK A QUESTION THERE IS NO REQUEST LEFT TO CARRY THE ANSWER. On the last attempt
            // the loop is about to end, so putting the prompt up would collect a choice, close the
            // prompt, and send nothing — the user watches themselves press Replace and watches it do
            // nothing, which is worse than being told plainly that the item was left behind.
            if (attempt == ConflictRoundCap - 1)
                break;

            // Anything that is not a collision already threw out of the client, so reaching here
            // means the host asked a question. Non-conflict refusals are still FileTransferHostException.
            var answer = await AskAboutConflictAsync(outcome, entryName);

            if (answer is FileConflictAction.Cancel) return (PasteItemOutcome.Cancelled, null);
            if (answer is FileConflictAction.Skip) return (PasteItemOutcome.Skipped, null);

            resolution = FileConflictPolicy.ResolutionFor(answer);
        }

        _logger.LogWarning(
            "Gave up on pasting {Entry} after {Attempts} attempts", entryName, ConflictRoundCap);
        return (PasteItemOutcome.GaveUp, null);
    }

    // ─── Filename collisions (RemEx-6vd8 protocol, PC half) ─────────────────────

    /// <summary>
    /// The collision currently being put to the user, or null when there is none.
    /// </summary>
    /// <remarks>
    /// **A TYPED STATE, NOT A SENTENCE.** Every earlier build wrote the host's own English into
    /// <c>StatusText</c> and stopped there, so the one refusal the user can actually answer
    /// looked exactly like the ones they cannot. What the host sends is a code
    /// (<c>FileTransferErrorCodes</c>); what this holds is that code plus the name it is about, and
    /// the view renders localized copy from both.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflictPrompt))]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    private FileConflictPrompt? _pendingConflict;

    /// <summary>Whether the collision prompt is on screen. Bound by the view.</summary>
    public bool HasConflictPrompt => PendingConflict is not null;

    /// <summary>
    /// Completed by whichever button the user presses, so the paste loop can resume where it stopped.
    /// </summary>
    private TaskCompletionSource<FileConflictAction>? _conflictAnswer;

    /// <summary>Puts one collision to the user and waits for their answer.</summary>
    private async Task<FileConflictAction> AskAboutConflictAsync(FileManageOutcome outcome, string entryName)
    {
        // The host names the file that collided; an older host sends the code and nothing else, and
        // a prompt that cannot say WHICH file is worse than the prose it replaced. The entry's own
        // name is the right fallback because the destination was built from it.
        var conflictingName = outcome.ConflictingName;
        var prompt = new FileConflictPrompt(
            outcome.ErrorCode,
            string.IsNullOrWhiteSpace(conflictingName) ? entryName : conflictingName);

        var answer = new TaskCompletionSource<FileConflictAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        _conflictAnswer = answer;
        PendingConflict = prompt;

        // THE SPINNER COMES DOWN WHILE THE APP IS WAITING ON A PERSON. Nothing is on the wire, and a
        // progress ring over a question the user is being asked reads as "working, do not touch" —
        // which is the opposite of what has to happen next.
        IsLoading = false;

        try
        {
            return await answer.Task;
        }
        finally
        {
            PendingConflict = null;
            _conflictAnswer = null;
            IsLoading = true;
        }
    }

    /// <summary>
    /// Delivers <paramref name="action"/> to whatever paste is waiting, if any.
    /// </summary>
    /// <remarks>
    /// THE OFFER LIST IS RE-CHECKED HERE, not merely used to draw buttons. A view that binds the
    /// wrong visibility, or a keyboard route reaching a collapsed button, would otherwise deliver an
    /// answer the policy withheld — and the answer withheld most often is the one that deletes a
    /// directory tree to make room for a file. Cancel is exempt: stopping is always allowed.
    /// </remarks>
    private void AnswerConflict(FileConflictAction action)
    {
        if (_conflictAnswer is not { } pending) return;
        if (action is not FileConflictAction.Cancel && PendingConflict is { } prompt && !prompt.Allows(action)) return;

        pending.TrySetResult(action);
    }

    /// <summary>
    /// Ends any open prompt with <paramref name="action"/>, for paths where nobody will answer it.
    /// </summary>
    /// <remarks>
    /// Disposal and a dropped connection both land here. Without it the paste loop stays parked on a
    /// <see cref="TaskCompletionSource{TResult}"/> nothing will ever complete, holding
    /// <c>IsLoading</c> on and the page in a state no button can leave.
    /// </remarks>
    private void EndConflictPrompt(FileConflictAction action) => _conflictAnswer?.TrySetResult(action);

    [RelayCommand]
    private void ReplaceOnConflict() => AnswerConflict(FileConflictAction.Replace);

    [RelayCommand]
    private void KeepBothOnConflict() => AnswerConflict(FileConflictAction.KeepBoth);

    [RelayCommand]
    private void SkipOnConflict() => AnswerConflict(FileConflictAction.Skip);

    [RelayCommand]
    private void CancelOnConflict() => AnswerConflict(FileConflictAction.Cancel);

    private bool CanPaste() =>
        SupportsCopyMove
        && HasClipboard
        && SelectedRemoteRoot is { IsWritable: true }
        && !IsRenaming
        && !IsCreatingFolder
        // A second paste started while the first is parked on a collision would answer the open
        // prompt's question with the wrong batch's items.
        && !HasConflictPrompt;

    // ─── Rename ──────────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRenameCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteRemoteCommand))]
    [NotifyCanExecuteChangedFor(nameof(PinCurrentFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCurrentRootCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    private bool _isRenaming;

    [ObservableProperty]
    private string _renameInputText = string.Empty;

    [RelayCommand(CanExecute = nameof(CanStartRename))]
    private void StartRename()
    {
        if (SelectedRemoteEntry is null) return;
        RenameInputText = SelectedRemoteEntry.Name;
        IsRenaming = true;
    }

    private bool CanStartRename() =>
        CanChangeFiles
        && SelectedRemoteEntry is { Name: not ".." }
        && SelectedRemoteRoot is { CanRename: true }
        && !IsRenaming
        && !IsCreatingFolder;

    [RelayCommand]
    private async Task ConfirmRenameAsync()
    {
        if (SelectedRemoteEntry is null || SelectedRemoteRoot is null) return;

        var newName = RenameInputText.Trim();
        if (string.IsNullOrWhiteSpace(newName) || newName == SelectedRemoteEntry.Name)
        {
            IsRenaming = false;
            return;
        }

        try
        {
            IsLoading = true;
            var oldName = SelectedRemoteEntry.Name;
            SetStatus(() => string.Format(LocalizationService.Instance["FileTransfer_RenamingFormat"], oldName, newName));
            var relativePath = CombineRemotePath(RemotePath, SelectedRemoteEntry.Name);
            await _client.RenameRemoteAsync(SelectedRemoteRoot.RootId, relativePath, newName, CancellationToken.None);
            SetStatus(() => LocalizationService.Instance["FileTransfer_RenameComplete"]);
            IsRenaming = false;
            ClearSelection();
            await BrowseRemoteAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Renaming an item on the connected device failed");
            if (IsPhoneSource)
                ShowPhoneChangeFailure(ex);
            else
                SetStatus(() => LocalizationService.Instance["FileTransfer_RenameFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsRenaming = false;
        RenameInputText = string.Empty;
    }

    // ─── New folder (mkdir) ───────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartRenameCommand))]
    private bool _isCreatingFolder;

    [ObservableProperty]
    private string _newFolderName = string.Empty;

    [RelayCommand(CanExecute = nameof(CanCreateFolder))]
    private void NewFolder()
    {
        NewFolderName = string.Empty;
        IsCreatingFolder = true;
    }

    private bool CanCreateFolder() =>
        SupportsMkdir
        && SelectedRemoteRoot is { IsWritable: true }
        && !IsRenaming
        && !IsCreatingFolder;

    [RelayCommand]
    private async Task ConfirmNewFolderAsync()
    {
        if (SelectedRemoteRoot is null) return;

        var name = NewFolderName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            IsCreatingFolder = false;
            return;
        }

        try
        {
            IsLoading = true;
            SetStatus(() => string.Format(LocalizationService.Instance["FileTransfer_CreatingFolderFormat"], name));
            await _client.MakeDirectoryRemoteAsync(SelectedRemoteRoot.RootId, RelativeCurrentFolder(), name, CancellationToken.None);
            SetStatus(() => LocalizationService.Instance["FileTransfer_CreateFolderComplete"]);
            IsCreatingFolder = false;
            await BrowseRemoteAsync();
        }
        catch (FileTransferHostException ex)
        {
            _logger.LogWarning(ex, "Creating a folder on the phone failed - the phone refused it");
            // The phone answers these with copy a user can act on, so show it verbatim.
            StatusText = ex.HostMessage;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Creating a folder on the phone failed");
            if (IsPhoneSource)
                ShowPhoneFailure(ex);
            else
                SetStatus(() => LocalizationService.Instance["FileTransfer_CreateFolderFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void CancelNewFolder()
    {
        IsCreatingFolder = false;
        NewFolderName = string.Empty;
    }

    // ─── Properties + thumbnail pane ───────────────────────────────────────────────

    [ObservableProperty]
    private bool _isPropertiesPaneOpen;

    [ObservableProperty]
    private FileMetadataResponse? _selectedMetadata;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    private string? _selectedThumbnailBase64;

    public bool HasThumbnail => !string.IsNullOrWhiteSpace(SelectedThumbnailBase64);

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private async Task ShowPropertiesAsync()
    {
        if (SelectedRemoteEntry is not { Name: not ".." } entry || SelectedRemoteRoot is null)
            return;

        IsPropertiesPaneOpen = true;
        SelectedMetadata = null;
        SelectedThumbnailBase64 = null;

        var relativePath = CombineRemotePath(RemotePath, entry.Name);

        try
        {
            SelectedMetadata = await _client.GetMetadataRemoteAsync(SelectedRemoteRoot.RootId, relativePath, CancellationToken.None);
        }
        catch (Exception ex) when (IsPhoneSource)
        {
            _logger.LogWarning(ex, "Loading item details from the phone failed");
            ShowPhoneFailure(ex);
        }
        catch (FileTransferHostException ex)
        {
            _logger.LogWarning(ex, "Loading item details from the phone failed - the phone refused it");
            // The phone answers these with copy a user can act on, so show it verbatim.
            StatusText = ex.HostMessage;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Loading item details from the phone failed");
            SetStatus(() => LocalizationService.Instance["FileTransfer_PropertiesFailedFormat"]);
        }

        if (!entry.IsDirectory && IsImageFile(entry.Name))
        {
            try
            {
                SelectedThumbnailBase64 = await _client.GetThumbnailRemoteAsync(
                    SelectedRemoteRoot.RootId, relativePath, FileTransferLimits.ThumbnailDefaultMaxDim, CancellationToken.None);
            }
            catch
            {
                // A missing/undecodable thumbnail is non-fatal — the pane still shows metadata.
                SelectedThumbnailBase64 = null;
            }
        }
    }

    private bool CanShowProperties() =>
        _client.SupportsV3 && SelectedRemoteEntry is { Name: not ".." } && SelectedRemoteRoot is not null && IsSourceConnected;

    /// <summary>
    /// A rename or delete on a phone that did not happen. When the phone itself refused, its own words
    /// are shown as it wrote them ("A file with that name already exists."): it writes its refusals for
    /// people, the same promise the other phone refusals here rely on. Everything else - unreachable,
    /// silent, switch off - gets the PC's own wording.
    /// </summary>
    private void ShowPhoneChangeFailure(Exception ex)
    {
        if (ex is FileTransferHostException refusal)
        {
            StatusText = refusal.HostMessage;
            return;
        }

        ShowPhoneFailure(ex);
    }

    /// <summary>
    /// Words a failed phone request for the person at the PC (RemEx-xt0af). The phone's own settings
    /// decide what it shares, so every refusal points there rather than at this PC.
    /// </summary>
    private void ShowPhoneFailure(Exception ex)
    {
        var key = ex switch
        {
            // The switch on the phone is off (or the phone predates it): the one refusal with something to
            // DO about it, so it is worded apart from "your phone said no" (RemEx-fgmne).
            PhoneChangesNotAllowedException => "FileTransfer_PhoneChangesOff",
            PhoneNotConnectedException => "FileTransfer_PhoneDisconnected",
            _ when _phoneConnection?.IsConnected != true => "FileTransfer_PhoneDisconnected",
            TimeoutException => "FileTransfer_PhoneNoAnswer",
            _ => "FileTransfer_PhoneRefused",
        };
        SetStatus(() => LocalizationService.Instance[key]);
    }

    [RelayCommand]
    private void CloseProperties()
    {
        IsPropertiesPaneOpen = false;
        SelectedMetadata = null;
        SelectedThumbnailBase64 = null;
    }

    // ─── Full-device volumes (informational; consent-gated) ─────────────────────────

    public ObservableCollection<FileVolumeInfo> Volumes { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVolumes))]
    private bool _fullBrowseGranted;

    public bool HasVolumes => Volumes.Count > 0;

    [RelayCommand(CanExecute = nameof(CanLoadVolumes))]
    private async Task LoadVolumesAsync()
    {
        if (!CanLoadVolumes())
            return;

        try
        {
            IsLoading = true;
            SetStatus(() => LocalizationService.Instance["FileTransfer_VolumesRequesting"]);
            var (volumes, granted, denyReason) = await _client.ListVolumesAsync(CancellationToken.None);
            Volumes.Clear();
            foreach (var volume in volumes)
                Volumes.Add(volume);
            FullBrowseGranted = granted;
            OnPropertyChanged(nameof(HasVolumes));
            // A REFUSAL NOBODY WAS ASKED FOR READS DIFFERENTLY (RemEx-jc4q). "Not granted" is true of
            // both and useful for only one: the peer being unreachable is the case with an action
            // attached, and it used to arrive as the same flat no.
            var outcome = VolumesResponseClassifier.Classify(granted, denyReason, errorMessage: null);

            // BROWSABLE, NOT JUST LISTED (RemEx-xt0af). The phone exposes whole-device browsing as one
            // storage folder the person picked; the phone's file host resolves it like any shared
            // folder, so it joins the folder picker as a read-only entry.
            if (outcome == VolumesOutcome.Granted)
                AddVolumesAsRoots(volumes);

            var volumeCount = Volumes.Count;
            SetStatus(() => outcome switch
            {
                VolumesOutcome.Granted => string.Format(
                    LocalizationService.Instance["FileTransfer_VolumesLoadedFormat"], volumeCount),
                VolumesOutcome.PeerUnreachable => LocalizationService.Instance["FileTransfer_VolumesPeerUnreachable"],
                VolumesOutcome.HostPromptTimedOut => LocalizationService.Instance["FileTransfer_VolumesHostPromptTimedOut"],
                // The phone's own switch decides this, so the message says where it is.
                _ => LocalizationService.Instance["FileTransfer_PhoneVolumesDenied"],
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Listing the phone's storage failed");
            ShowPhoneFailure(ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanLoadVolumes() => ShowVolumesButton && IsSourceConnected;

    /// <summary>Adds each whole-device volume to the folder picker as a read-only root, once.</summary>
    private void AddVolumesAsRoots(IEnumerable<FileVolumeInfo> volumes)
    {
        foreach (var volume in volumes)
        {
            if (RemoteRoots.Any(root => string.Equals(root.RootId, volume.Id, StringComparison.Ordinal)))
                continue;

            RemoteRoots.Add(new FileSharedRoot
            {
                RootId = volume.Id,
                DisplayName = volume.Label,
                IsWritable = false,
            });
        }
    }

    // ─── SHA-256 verification (kept from 2.0) ───────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerifiedHash))]
    private string? _verifiedHash;

    public bool HasVerifiedHash => VerifiedHash is not null;

    [RelayCommand(CanExecute = nameof(CanVerifyHash))]
    private async Task VerifyHashAsync()
    {
        if (SelectedRemoteEntry is null || SelectedRemoteRoot is null) return;

        try
        {
            IsLoading = true;
            VerifiedHash = null;
            var hashedName = SelectedRemoteEntry.Name;
            SetStatus(() => string.Format(LocalizationService.Instance["FileTransfer_HashComputingFormat"], hashedName));
            var relativePath = CombineRemotePath(RemotePath, SelectedRemoteEntry.Name);
            var hash = await _client.VerifyRemoteHashAsync(SelectedRemoteRoot.RootId, relativePath, CancellationToken.None);
            VerifiedHash = hash;
            SetStatus(() => LocalizationService.Instance["FileTransfer_HashComplete"]);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Verifying a transferred file hash failed");
            SetStatus(() => LocalizationService.Instance["FileTransfer_HashFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanVerifyHash() =>
        !IsPhoneSource
        && SelectedRemoteEntry is { IsDirectory: false }
        && SelectedRemoteRoot is not null
        && IsSourceConnected;

    // ─── Root management (kept from 2.0) ─────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanPinCurrentFolder))]
    private async Task PinCurrentFolderAsync()
    {
        if (SelectedRemoteRoot is null || RemotePath == "/" || RemotePath == "\\") return;

        try
        {
            IsLoading = true;
            SetStatus(() => LocalizationService.Instance["FileTransfer_PinningFolder"]);
            var updatedRoots = await _client.AddRemoteRootAsync(SelectedRemoteRoot.RootId, RemotePath, CancellationToken.None);
            ReplaceRemoteRoots(updatedRoots);
            SetStatus(() => LocalizationService.Instance["FileTransfer_PinComplete"]);
        }
        catch (FileTransferHostException ex)
        {
            _logger.LogWarning(ex, "Pinning the current folder failed - the phone refused it");
            // The phone answers these with copy a user can act on, so show it verbatim.
            StatusText = ex.HostMessage;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pinning the current folder failed");
            SetStatus(() => LocalizationService.Instance["FileTransfer_PinFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanPinCurrentFolder() =>
        !IsPhoneSource
        && SelectedRemoteRoot is not null
        && RemotePath != "/" && RemotePath != "\\"
        && !IsRenaming;

    [RelayCommand(CanExecute = nameof(CanRemoveCurrentRoot))]
    private async Task RemoveCurrentRootAsync()
    {
        if (SelectedRemoteRoot is null) return;

        try
        {
            IsLoading = true;
            var rootName = SelectedRemoteRoot.DisplayName;
            SetStatus(() => string.Format(LocalizationService.Instance["FileTransfer_RemovingRootFormat"], rootName));
            var updatedRoots = await _client.RemoveRemoteRootAsync(SelectedRemoteRoot.RootId, CancellationToken.None);
            ReplaceRemoteRoots(updatedRoots);
            SetStatus(() => LocalizationService.Instance["FileTransfer_RemoveRootComplete"]);
        }
        catch (FileTransferHostException ex)
        {
            _logger.LogWarning(ex, "Removing the shared folder failed - the phone refused it");
            // The phone answers these with copy a user can act on, so show it verbatim.
            StatusText = ex.HostMessage;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Removing the shared folder failed");
            SetStatus(() => LocalizationService.Instance["FileTransfer_RemoveRootFailedFormat"]);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanRemoveCurrentRoot() =>
        !IsPhoneSource
        && SelectedRemoteRoot is { CanRemoveRoot: true }
        && !IsRenaming;

    private void ReplaceRemoteRoots(IReadOnlyList<FileSharedRoot> roots)
    {
        var previousRootId = SelectedRemoteRoot?.RootId;
        RemoteRoots.Clear();
        foreach (var root in roots.OrderBy(r => r.DisplayName))
            RemoteRoots.Add(root);
        SelectedRemoteRoot = RemoteRoots.FirstOrDefault(r => r.RootId == previousRootId)
            ?? RemoteRoots.FirstOrDefault(r => r.IsWritable)
            ?? RemoteRoots.FirstOrDefault();
    }

    // ─── Lifecycle ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// <see cref="RemoteRootHint"/> resolves its text from <see cref="LocalizationService"/> at
    /// get-time, so a language switch changes what it would return without anything on this
    /// view-model changing - and therefore without a notification. Re-raise it explicitly. The
    /// status line is re-worded from its recipe for the same reason (sweep D7, <see cref="SetStatus"/>).
    /// </summary>
    private void OnLocaleChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => ApplyLocaleChange());

    internal void ApplyLocaleChange()
    {
        OnPropertyChanged(nameof(RemoteRootHint));
        RenderStatus();
    }

    public void Dispose()
    {
        // Not optional: LocalizationService.Instance is a process-lifetime singleton, so staying
        // subscribed would pin this view-model for the life of the app.
        LocalizationService.Instance.PropertyChanged -= OnLocaleChanged;
        Tree.Dispose();

        _connection.PropertyChanged -= OnConnectionPropertyChanged;
        TransferQueue.Changed -= OnQueueChanged;
        TransferQueue.ItemCompleted -= OnTransferCompleted;
        // Only disposed when this view model actually owns it (RemEx-rjnbo.1) - a queue handed in
        // by ShellViewModel outlives this page and is ShellViewModel's to dispose.
        if (_ownsTransferQueue)
            TransferQueue.Dispose();
        _searchCts?.Cancel();

        // A paste parked on an unanswered collision would never resume, so its continuation — and
        // the IsLoading it restores — would be stranded for the life of the process.
        EndConflictPrompt(FileConflictAction.Cancel);

        if (_subscribedPhoneAccess is not null)
        {
            _subscribedPhoneAccess.AvailabilityChanged -= OnPhoneAvailabilityChanged;
            _subscribedPhoneAccess = null;
        }

        ClosePhoneConnection();
        DisposeExplorer();
        _pcClient.Dispose();
    }

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ConnectionViewModel.IsConnected))
            return;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            UploadCommand.NotifyCanExecuteChanged();
            DownloadCommand.NotifyCanExecuteChanged();
            DownloadFolderCommand.NotifyCanExecuteChanged();
            UploadFolderCommand.NotifyCanExecuteChanged();
            VerifyHashCommand.NotifyCanExecuteChanged();
            SearchCommand.NotifyCanExecuteChanged();
            LoadVolumesCommand.NotifyCanExecuteChanged();

            // NOBODY IS LEFT TO ANSWER A COLLISION ONCE THE PHONE IS GONE. The retry would fail on a
            // dead socket anyway, and leaving the prompt up asks the user to choose between three
            // buttons that can no longer do anything.
            if (!_connection.IsConnected && !IsPhoneSource)
                EndConflictPrompt(FileConflictAction.Cancel);

            // The PC's own host coming back says nothing about a phone being browsed.
            if (_connection.IsConnected && !IsPhoneSource && RemoteRoots.Count == 0)
                _ = LoadRemoteRootsAsync();
            else
                RefreshSources();
        });
    }

    // ─── Path helpers ─────────────────────────────────────────────────────────────────

    /// <summary>The current folder as a root-relative path the host understands (empty string == root).</summary>
    private string RelativeCurrentFolder() =>
        RemotePath is "/" or "\\" or "" ? string.Empty : RemotePath.Replace('\\', '/').TrimStart('/');

    private static string CombineRemotePath(string currentPath, string childName)
    {
        var normalizedCurrentPath = string.IsNullOrWhiteSpace(currentPath) ? "/" : currentPath.Replace('\\', '/');
        return normalizedCurrentPath == "/"
            ? childName
            : $"{normalizedCurrentPath.TrimEnd('/')}/{childName}";
    }

    private static string GetParentRemotePath(string currentPath)
    {
        var normalizedPath = string.IsNullOrWhiteSpace(currentPath) ? "/" : currentPath.Replace('\\', '/').TrimEnd('/');
        if (normalizedPath.Length == 0 || normalizedPath == "/")
            return "/";

        var separatorIndex = normalizedPath.LastIndexOf('/');
        return separatorIndex <= 0 ? "/" : normalizedPath[..separatorIndex];
    }

    private static bool IsImageFile(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
    }

    // ─── Pure helpers (unit-tested directly) ───────────────────────────────────────────

    /// <summary>
    /// Sorts a folder listing for display: the "up" placeholder ("..") always first, then directories
    /// before files, then by the chosen field/direction. Pure and side-effect free for unit testing.
    /// </summary>
    public static IReadOnlyList<FileEntry> SortEntries(IEnumerable<FileEntry> entries, FileSortField field, bool descending)
    {
        var list = entries.ToList();
        var parent = list.Where(e => e.Name == "..").ToList();
        var rest = list.Where(e => e.Name != "..");

        IOrderedEnumerable<FileEntry> ordered = rest.OrderByDescending(e => e.IsDirectory);
        ordered = field switch
        {
            FileSortField.Size => descending
                ? ordered.ThenByDescending(e => e.SizeBytes)
                : ordered.ThenBy(e => e.SizeBytes),
            FileSortField.Modified => descending
                ? ordered.ThenByDescending(e => e.ModifiedUnixMs)
                : ordered.ThenBy(e => e.ModifiedUnixMs),
            _ => descending
                ? ordered.ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
        };

        return parent.Concat(ordered).ToList();
    }

    /// <summary>
    /// Builds the tappable breadcrumb trail for a remote path. The first segment is the root; each
    /// subsequent segment carries the absolute remote path it navigates to. Pure for unit testing.
    /// </summary>
    public static IReadOnlyList<BreadcrumbSegment> BuildBreadcrumbSegments(string path, string rootLabel)
    {
        var segments = new List<BreadcrumbSegment> { new(rootLabel, "/") };

        var normalized = string.IsNullOrWhiteSpace(path) ? "/" : path.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0)
            return segments;

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var running = string.Empty;
        foreach (var part in parts)
        {
            running = running.Length == 0 ? part : $"{running}/{part}";
            segments.Add(new BreadcrumbSegment(part, "/" + running));
        }

        return segments;
    }
}

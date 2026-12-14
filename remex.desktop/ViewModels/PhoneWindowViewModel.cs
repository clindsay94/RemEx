using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Remex.Core.Guards;
using Remex.Core.Logging;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.Clipboard;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.ViewModels;

public enum PhoneWindowState
{
    NoPhone,
    Ready,
    Waiting,
    Live,
    Ended,
    DecoderMissing,
}

/// <summary>What the control row shows while live (phase 2, the cross-unit contract's window text).</summary>
public enum PhoneControlState
{
    /// <summary>Not live, a mirror loop, or the PC never asked for control: no row at all.</summary>
    Hidden,
    Active,
    /// <summary>The phone allows control and the person paused it on this PC.</summary>
    Paused,
    NotEnabledOnPhone,
    SingleApp,
}

/// <summary>The phone window (RemEx-lycq5): one phone's screen, live, and controlled from the PC when the phone allows it.</summary>
/// <remarks>
/// The host's <see cref="IPhoneScreenService"/> is resolved on every use and a null is never cached, so the window
/// works (as <see cref="PhoneWindowState.NoPhone"/>) before the host has registered it. Its events arrive on
/// background threads: state is posted to the UI thread, but frames are copied into <see cref="Frames"/> inside
/// the handler, because the decoder's buffer is valid only until the handler returns.
/// </remarks>
public sealed partial class PhoneWindowViewModel : ObservableObject, IDisposable
{
    private const string LogCategory = "PhoneWindow";
    private const string NoPhoneKey = "PhoneWindow_NoPhone";
    private const string WaitingKey = "PhoneWindow_Waiting";
    private const string LiveKey = "PhoneWindow_LiveName";
    private const string MirrorLoopKey = "PhoneWindow_MirrorLoop";
    private const string ClosedReason = "closed";
    private const string IdleReason = "idle";
    private const string DecoderMissingReason = "decoder_missing";
    private const string ControlPausedKey = "PhoneWindow_ControlPaused";
    private const string ControlNotEnabledKey = "PhoneWindow_ControlNotEnabled";
    private const string ControlSingleAppKey = "PhoneWindow_ControlSingleApp";
    private const string PasteTooLongKey = "PhoneWindow_PasteTooLong";

    // Far past an encoder's 16-pixel padding, far short of a rotation.
    private const double PictureAspectTolerance = 0.03;

    // A typical phone held upright, until the first stream says otherwise.
    private const double DefaultAspectRatio = 9.0 / 19.5;

    private readonly Func<IPhoneScreenService?> _resolveService;
    private readonly PhoneWindowStore _store;
    private readonly TimeProvider _time;
    private readonly PhoneGlancePolicy _glance;
    private readonly IHostClipboard _clipboard;
    private IPhoneScreenService? _subscribed;
    private PhoneWindowSettings _settings = new();
    private PhoneScreenSessionState? _session;
    private IReadOnlyList<DesktopViewer> _viewers = [];
    private bool _focused = true;
    private bool _hovered;
    private bool _hidden;
    private bool _inGlance;
    private ITimer? _glanceTimer;
    private bool _applyingSettings;
    private string? _lastRequestedClientId;
    private Task _lastSave = Task.CompletedTask;
    private volatile bool _framesAllowed;
    private bool _disposed;

    public PhoneWindowViewModel(Func<IPhoneScreenService?> resolveService, PhoneWindowStore store, TimeProvider time, IHostClipboard clipboard)
    {
        _resolveService = Guard.NotNull(resolveService);
        _store = Guard.NotNull(store);
        _time = Guard.NotNull(time);
        _clipboard = Guard.NotNull(clipboard);
        _glance = new PhoneGlancePolicy(_time);
        LocalizationService.Instance.PropertyChanged += OnLocaleChanged;
    }

    /// <summary>Test seam (InternalsVisibleTo): how host events reach the UI thread; tests run them inline.</summary>
    internal Action<Action> PostToUi { get; set; } = work => Dispatcher.UIThread.Post(work);

    /// <summary>Test seam: the settings write most recently queued.</summary>
    internal Task PendingSave => _lastSave;

    /// <summary>The newest decoded frame, for the <c>VideoSurface</c>.</summary>
    public FrameMailbox Frames { get; } = new();

    public ObservableCollection<PhoneScreenPhone> Phones { get; } = [];

    public IReadOnlyList<string> Presets => PhoneWindowPresets.All;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowMyPhoneCommand))]
    [NotifyCanExecuteChangedFor(nameof(TryAgainCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyPropertyChangedFor(nameof(ShowVideo), nameof(ShowMessage), nameof(ShowShowMyPhoneButton),
        nameof(ShowTryAgainButton), nameof(ShowPhonePickerNow), nameof(ShowStopButton))]
    private PhoneWindowState _state = PhoneWindowState.NoPhone;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(MessageText))]
    private string _stateKey = NoPhoneKey;

    /// <summary>The state's one line, in the current language.</summary>
    public string StateText => LocalizationService.Instance[StateKey];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowVideo), nameof(ShowMessage), nameof(MessageText))]
    private bool _isMirrorLoop;

    /// <summary>The video shows only while live, and never as a mirror of itself.</summary>
    public bool ShowVideo => State == PhoneWindowState.Live && !IsMirrorLoop;

    public bool ShowMessage => !ShowVideo;

    /// <summary>The one line the window shows in place of the video.</summary>
    public string MessageText => IsMirrorLoop ? LocalizationService.Instance[MirrorLoopKey] : StateText;

    public bool ShowShowMyPhoneButton => State == PhoneWindowState.Ready;

    public bool ShowTryAgainButton => State == PhoneWindowState.Ended;

    public bool ShowStopButton => State is PhoneWindowState.Waiting or PhoneWindowState.Live;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowMyPhoneCommand))]
    [NotifyCanExecuteChangedFor(nameof(TryAgainCommand))]
    private PhoneScreenPhone? _selectedPhone;

    public bool ShowPhonePicker => Phones.Count > 1;

    /// <summary>The picker only matters while a phone can be chosen.</summary>
    public bool ShowPhonePickerNow => ShowPhonePicker && State is PhoneWindowState.Ready or PhoneWindowState.Ended;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPresetIndex))]
    private string _selectedPreset = PhoneWindowPresets.Balanced;

    /// <summary><see cref="SelectedPreset"/> as a position in <see cref="Presets"/>, for the quality list.</summary>
    public int SelectedPresetIndex
    {
        get => Math.Max(0, PhoneWindowPresets.All.ToList().IndexOf(SelectedPreset));
        set
        {
            if (value >= 0 && value < PhoneWindowPresets.All.Count)
                SelectedPreset = PhoneWindowPresets.All[value];
        }
    }

    /// <summary>Width over height of the stream.</summary>
    [ObservableProperty]
    private double _aspectRatio = DefaultAspectRatio;

    /// <summary>Where the window last sat for the current phone, or null.</summary>
    public PhoneWindowBounds? SavedBounds =>
        CurrentPhoneId() is { } id && _settings.Phones.TryGetValue(id, out var bounds) ? bounds : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowControlRow), nameof(ShowControlButtons), nameof(ShowControlToggle),
        nameof(ShowControlLine), nameof(ControlLineText), nameof(IsControlPaused), nameof(IsControlOn))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(HomeCommand), nameof(RecentsCommand))]
    private PhoneControlState _controlState = PhoneControlState.Hidden;

    /// <summary>Only the picture in its frame; the toolbar and navigation row are hidden. Remembered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChrome))]
    private bool _isScreenOnly;

    /// <summary>The toolbar above the picture and the navigation row below it.</summary>
    public bool ShowChrome => !IsScreenOnly;

    /// <summary>What the right, middle, back and forward mouse buttons do over the picture.</summary>
    public PhoneMouseButtons MouseButtons => _settings.MouseButtons;

    /// <summary>The right button's <see cref="PhoneMouseAction"/>, as a position in the settings list.</summary>
    public int RightButtonActionIndex
    {
        get => (int)MouseButtons.Right;
        set => SetMouseAction(value, action => MouseButtons with { Right = action });
    }

    public int MiddleButtonActionIndex
    {
        get => (int)MouseButtons.Middle;
        set => SetMouseAction(value, action => MouseButtons with { Middle = action });
    }

    /// <summary>The mouse's back button (XButton1).</summary>
    public int BackButtonActionIndex
    {
        get => (int)MouseButtons.XButton1;
        set => SetMouseAction(value, action => MouseButtons with { XButton1 = action });
    }

    /// <summary>The mouse's forward button (XButton2).</summary>
    public int ForwardButtonActionIndex
    {
        get => (int)MouseButtons.XButton2;
        set => SetMouseAction(value, action => MouseButtons with { XButton2 = action });
    }

    [RelayCommand]
    private void ResetMouseButtons() => SetMouseButtons(new PhoneMouseButtons());

    [RelayCommand]
    private void EnterScreenOnly() => IsScreenOnly = true;

    [RelayCommand]
    private void ShowControls() => IsScreenOnly = false;

    // A list being rebuilt reports -1; that is not a choice.
    private void SetMouseAction(int index, Func<PhoneMouseAction, PhoneMouseButtons> change)
    {
        if (Enum.IsDefined((PhoneMouseAction)index))
            SetMouseButtons(change((PhoneMouseAction)index));
    }

    private void SetMouseButtons(PhoneMouseButtons buttons)
    {
        if (buttons == MouseButtons)
            return;

        _settings = _settings with { MouseButtons = buttons };
        QueueSave();
        RaiseMouseButtonsChanged();
    }

    private void RaiseMouseButtonsChanged()
    {
        OnPropertyChanged(nameof(MouseButtons));
        OnPropertyChanged(nameof(RightButtonActionIndex));
        OnPropertyChanged(nameof(MiddleButtonActionIndex));
        OnPropertyChanged(nameof(BackButtonActionIndex));
        OnPropertyChanged(nameof(ForwardButtonActionIndex));
    }

    partial void OnIsScreenOnlyChanged(bool value)
    {
        if (_applyingSettings)
            return;

        _settings = _settings with { ScreenOnly = value };
        QueueSave();
    }

    /// <summary>A one-off notice while control is active (a paste over the cap); the next input clears it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowControlLine), nameof(ControlLineText))]
    private string? _controlNoticeKey;

    public bool ShowControlRow => ControlState != PhoneControlState.Hidden;

    /// <summary>Notifications, only while the PC may control the phone. Back, Home and Recents stay in the
    /// navigation row and are disabled instead.</summary>
    public bool ShowControlButtons => ControlState == PhoneControlState.Active;

    /// <summary>The pause switch, offered whenever the phone allows control.</summary>
    public bool ShowControlToggle => ControlState is PhoneControlState.Active or PhoneControlState.Paused;

    public bool ShowControlLine => ControlLineKey is not null;

    /// <summary>Why control is unavailable, or the notice, in the current language; empty when there is none.</summary>
    public string ControlLineText => ControlLineKey is { } key ? LocalizationService.Instance[key] : string.Empty;

    private string? ControlLineKey => ControlState switch
    {
        PhoneControlState.Paused => ControlPausedKey,
        PhoneControlState.NotEnabledOnPhone => ControlNotEnabledKey,
        PhoneControlState.SingleApp => ControlSingleAppKey,
        PhoneControlState.Active => ControlNoticeKey,
        _ => null,
    };

    /// <summary>Control paused on this PC for the current phone; remembered per phone.</summary>
    public bool IsControlPaused
    {
        get => CurrentPhoneId() is { } id && _settings.ControlPausedPhones.Contains(id);
        set
        {
            if (value == IsControlPaused || CurrentPhoneId() is not { } id)
                return;

            var paused = new HashSet<string>(_settings.ControlPausedPhones, StringComparer.Ordinal);
            if (value)
                paused.Add(id);
            else
                paused.Remove(id);

            _settings = _settings with { ControlPausedPhones = paused };
            QueueSave();
            OnPropertyChanged(nameof(IsControlPaused));
            OnPropertyChanged(nameof(IsControlOn));
            UpdateControlState();
        }
    }

    /// <summary>The control switch's two-way binding: the inverse of <see cref="IsControlPaused"/>.</summary>
    public bool IsControlOn
    {
        get => !IsControlPaused;
        set => IsControlPaused = !value;
    }

    /// <summary>
    /// Sends one input to the phone if the phone granted control (and typing, for keys and text), the person has
    /// not paused it, and the picture on screen has the shape of the phone's latest meta. False means nothing went.
    /// </summary>
    public bool TrySend(PhoneScreenInput input) => TrySend(input, paintedPicture: null);

    /// <summary>
    /// <see cref="TrySend(PhoneScreenInput)"/> for an input mapped against the picture actually painted, which can
    /// lag the newest frame by one; a coordinate input needs both to have the meta's shape.
    /// </summary>
    public bool TrySend(PhoneScreenInput input, (int Width, int Height)? paintedPicture)
    {
        ArgumentNullException.ThrowIfNull(input);

        // A touch cancel only lifts a finger the PC put down, so pausing control or losing the picture still sends
        // it; the service's own gate still decides whether it goes.
        var lift = input is { Kind: PhoneScreenInputKinds.Touch, Phase: PhoneScreenTouchPhases.Cancel };
        if ((lift ? _session?.Phase != PhoneScreenPhase.Live : ControlState != PhoneControlState.Active)
            || _session is not { } session || ResolveService() is not { } service)
            return false;

        if (input.Kind is PhoneScreenInputKinds.Key or PhoneScreenInputKinds.Text && !session.TypingAvailable)
            return false;

        // A tap aimed at a portrait picture must not land on a phone that has already turned landscape.
        if (!lift && input.X is not null
            && (!MatchesMeta(Frames.LastSize, session) || (paintedPicture is { } painted && !MatchesMeta(painted, session))))
            return false;

        if (service.SendInput(input) != PhoneScreenInputResult.Queued)
            return false;

        if (!lift)
            ControlNoticeKey = null;
        return true;
    }

    /// <summary>Types the PC clipboard into the phone, in order; too much text says so and sends nothing.</summary>
    public async Task PasteAsync()
    {
        if (!CanType())
            return;

        var text = await _clipboard.GetTextAsync();
        if (text is null || !CanType())
            return;

        var pieces = PhoneKeyMapper.Paste(text, out var tooLong);
        if (tooLong)
        {
            ControlNoticeKey = PasteTooLongKey;
            return;
        }

        foreach (var piece in pieces)
        {
            // A gap in the middle of a paste would type the rest out of place.
            if (!TrySend(piece))
                break;
        }
    }

    private bool CanType() => ControlState == PhoneControlState.Active && _session?.TypingAvailable == true;

    private bool CanNavigate() => ControlState == PhoneControlState.Active;

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Back() => TrySend(Global(PhoneScreenGlobalKeys.Back));

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Home() => TrySend(Global(PhoneScreenGlobalKeys.Home));

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Recents() => TrySend(Global(PhoneScreenGlobalKeys.Recents));

    [RelayCommand]
    private void Notifications() => TrySend(Global(PhoneScreenGlobalKeys.Notifications));

    private static PhoneScreenInput Global(string keyName) => new(PhoneScreenInputKinds.Global, KeyName: keyName);

    private static bool MatchesMeta((int Width, int Height)? size, PhoneScreenSessionState session)
    {
        if (size is not { Width: > 0, Height: > 0 } picture || session.Width <= 0 || session.Height <= 0)
            return false;

        var meta = (double)session.Width / session.Height;
        var shown = (double)picture.Width / picture.Height;
        return Math.Abs(shown - meta) <= meta * PictureAspectTolerance;
    }

    private void UpdateControlState()
    {
        ControlState = State != PhoneWindowState.Live || IsMirrorLoop || _session is not { Phase: PhoneScreenPhase.Live } session
            ? PhoneControlState.Hidden
            : session.ControlAvailable
                ? IsControlPaused ? PhoneControlState.Paused : PhoneControlState.Active
                : session.ControlBlockedReason switch
                {
                    PhoneScreenControlBlockedReasons.Off => PhoneControlState.NotEnabledOnPhone,
                    PhoneScreenControlBlockedReasons.AppScope => PhoneControlState.SingleApp,
                    _ => PhoneControlState.Hidden,
                };
    }

    partial void OnControlStateChanged(PhoneControlState value) => ControlNoticeKey = null;

    /// <summary>Reads the saved settings and the phones that can be shown. Call once before showing the window.</summary>
    public async Task LoadAsync()
    {
        _settings = await _store.LoadAsync();
        _applyingSettings = true;
        try
        {
            SelectedPreset = PhoneWindowPresets.Normalise(_settings.Preset);
            IsScreenOnly = _settings.ScreenOnly;
        }
        finally
        {
            _applyingSettings = false;
        }

        RaiseMouseButtonsChanged();
        RefreshPhones();
        if (ResolveService() is { } service)
            ApplySession(service.State);
    }

    /// <summary>The settings as last loaded or changed. The card writes its shortcut through <see cref="UpdateSettings"/>.</summary>
    public PhoneWindowSettings Settings => _settings;

    /// <summary>Changes the settings and queues a save; one writer, so no change is lost to another's.</summary>
    public void UpdateSettings(Func<PhoneWindowSettings, PhoneWindowSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _settings = change(_settings);
        QueueSave();
    }

    /// <summary>The hotkey's request: the last-used phone, if it is here and nothing is running.</summary>
    public void RequestLastUsedPhoneIfIdle()
    {
        RefreshPhones();
        if (State is not (PhoneWindowState.Ready or PhoneWindowState.Ended)
            || Find(_settings.LastPhoneClientId) is not { } phone)
            return;

        SelectedPhone = phone;
        RequestPhoneAsync(phone, inReplyToOfferId: null).FireAndForget("PhoneWindow.Hotkey");
    }

    /// <summary>Re-reads the phones that can be shown; the app calls this when phones come and go.</summary>
    public void RefreshPhones()
    {
        var available = ResolveService()?.AvailablePhones() ?? [];

        if (!Phones.SequenceEqual(available))
        {
            var keep = SelectedPhone?.ClientId;
            Phones.Clear();
            foreach (var phone in available)
                Phones.Add(phone);

            OnPhonesChanged();
            SelectedPhone = Find(keep) ?? Find(_settings.LastPhoneClientId) ?? Phones.FirstOrDefault();
        }
        else if (SelectedPhone is null && Phones.Count > 0)
        {
            SelectedPhone = Find(_settings.LastPhoneClientId) ?? Phones[0];
        }

        if (State is PhoneWindowState.NoPhone or PhoneWindowState.Ready)
            ShowReadyOrNoPhone();
    }

    /// <summary>The phone offered to show itself; ask for it, quoting the offer.</summary>
    public void AcceptOffer(PhoneScreenOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (State is PhoneWindowState.Waiting or PhoneWindowState.Live)
        {
            InMemoryLogSink.Append(LogLevel.Information, LogCategory,
                $"Ignored an offer from {offer.Phone.ClientId}: a session with {CurrentPhoneId()} is already running", null);
            return;
        }

        if (ResolveService() is null)
            return;

        RefreshPhones();
        var phone = Find(offer.Phone.ClientId);
        if (phone is null)
        {
            phone = offer.Phone;
            Phones.Add(phone);
            OnPhonesChanged();
        }

        SelectedPhone = phone;
        RequestPhoneAsync(phone, offer.OfferId).FireAndForget("PhoneWindow.AcceptOffer");
    }

    /// <summary>The window's focus, pointer-over and minimized/hidden state, for glance mode.</summary>
    public void SetAttention(bool focused, bool hovered, bool hidden)
    {
        _focused = focused;
        _hovered = hovered;
        _hidden = hidden;
        EvaluateGlance();
    }

    /// <summary>The phones viewing this PC changed; a phone viewing the PC it is shown on is a mirror loop.</summary>
    public void OnDesktopViewersChanged(IReadOnlyList<DesktopViewer> viewers)
    {
        _viewers = Guard.NotNull(viewers);
        UpdateMirrorLoop();
    }

    /// <summary>Remembers where the window sits for the current phone, keeping its pin.</summary>
    public void RememberBounds(PhoneWindowBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        if (CurrentPhoneId() is not { } id)
            return;

        SaveBoundsFor(id, bounds with { IsPinned = IsPinned });
    }

    /// <summary>The window is closing: stop any session it started.</summary>
    public async Task CloseAsync()
    {
        _framesAllowed = false;
        CancelGlanceTimer();
        var service = ResolveService();
        var active = State is PhoneWindowState.Waiting or PhoneWindowState.Live
            || service?.State.Phase is PhoneScreenPhase.Requesting or PhoneScreenPhase.WaitingForPhone or PhoneScreenPhase.Live;
        if (service is not null && active)
            await service.StopAsync(ClosedReason);

        Frames.Reset();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _framesAllowed = false;
        CancelGlanceTimer();
        Attach(null);
        LocalizationService.Instance.PropertyChanged -= OnLocaleChanged;
    }

    private bool CanShowMyPhone() =>
        SelectedPhone is not null && State is PhoneWindowState.Ready or PhoneWindowState.Ended;

    [RelayCommand(CanExecute = nameof(CanShowMyPhone))]
    private async Task ShowMyPhoneAsync()
    {
        if (SelectedPhone is { } phone && State is not (PhoneWindowState.Waiting or PhoneWindowState.Live))
            await RequestPhoneAsync(phone, inReplyToOfferId: null);
    }

    private bool CanTryAgain() => State == PhoneWindowState.Ended && (SelectedPhone is not null || _lastRequestedClientId is not null);

    [RelayCommand(CanExecute = nameof(CanTryAgain))]
    private async Task TryAgainAsync()
    {
        if (State is PhoneWindowState.Waiting or PhoneWindowState.Live)
            return;

        if ((Find(_lastRequestedClientId) ?? SelectedPhone) is { } phone)
            await RequestPhoneAsync(phone, inReplyToOfferId: null);
    }

    private bool CanStop() => State is PhoneWindowState.Waiting or PhoneWindowState.Live;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        _framesAllowed = false;
        if (ResolveService() is { } service)
            await service.StopAsync(ClosedReason);
    }

    private async Task RequestPhoneAsync(PhoneScreenPhone phone, string? inReplyToOfferId)
    {
        if (ResolveService() is not { } service)
        {
            ShowReadyOrNoPhone();
            return;
        }

        _lastRequestedClientId = phone.ClientId;
        _session = null;
        IsMirrorLoop = false;
        Show(PhoneWindowState.Waiting, WaitingKey);

        try
        {
            await service.RequestAsync(phone.ClientId, PhoneWindowPresets.For(SelectedPreset), inReplyToOfferId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, LogCategory, $"Asking {phone.ClientId} for its screen failed", ex);
            Show(PhoneWindowState.Ended, PhoneEndReasonText.DisconnectedKey);
        }

        _settings = _settings with { LastPhoneClientId = phone.ClientId };
        QueueSave();
    }

    private void OnServiceStateChanged(object? sender, PhoneScreenSessionState state)
    {
        if (sender is not null && !ReferenceEquals(sender, _subscribed))
            return;

        PostToUi(() =>
        {
            if (!_disposed)
                ApplySession(state);
        });
    }

    // Decoder thread. Offer copies the frame before the decoder's buffer goes away.
    private void OnFrameReady(object? sender, PhoneScreenFrame frame)
    {
        if (!_framesAllowed || sender is not IPhoneScreenService service || service.State.Phase != PhoneScreenPhase.Live)
            return;

        Frames.Offer(frame.Width, frame.Height, frame.Stride, frame.Bgra.Span, frame.Sequence);
    }

    private void ApplySession(PhoneScreenSessionState state)
    {
        _session = state;
        if (state.Width > 0 && state.Height > 0)
            AspectRatio = (double)state.Width / state.Height;

        if (!state.DecoderAvailable || state.EndReason == DecoderMissingReason)
        {
            Show(PhoneWindowState.DecoderMissing, PhoneEndReasonText.FfmpegMissingKey);
        }
        else
        {
            switch (state.Phase)
            {
                case PhoneScreenPhase.Idle:
                    if (State != PhoneWindowState.Ended)
                        ShowReadyOrNoPhone();
                    break;
                case PhoneScreenPhase.Requesting:
                case PhoneScreenPhase.WaitingForPhone:
                    Show(PhoneWindowState.Waiting, WaitingKey);
                    break;
                case PhoneScreenPhase.Live:
                    if (State != PhoneWindowState.Live)
                    {
                        var preset = PhoneWindowPresets.For(SelectedPreset);
                        _glance.SetPreset(preset.Fps, preset.BitrateKbps);
                    }

                    Show(PhoneWindowState.Live, LiveKey);
                    break;
                case PhoneScreenPhase.Ended:
                    var key = PhoneEndReasonText.KeyFor(state.EndReason);
                    if (key == PhoneEndReasonText.ReadyKey)
                        ShowReadyOrNoPhone();
                    else
                        Show(PhoneWindowState.Ended, key);
                    break;
            }
        }

        if (State != PhoneWindowState.Live)
            Frames.Reset();

        UpdateMirrorLoop();
        EvaluateGlance();
    }

    private void Show(PhoneWindowState state, string key)
    {
        State = state;
        StateKey = key;
        if (state != PhoneWindowState.Live)
            _framesAllowed = false;

        UpdateControlState();
    }

    private void ShowReadyOrNoPhone()
    {
        if (ResolveService() is null || Phones.Count == 0)
            Show(PhoneWindowState.NoPhone, NoPhoneKey);
        else
            Show(PhoneWindowState.Ready, PhoneEndReasonText.ReadyKey);
    }

    private void UpdateMirrorLoop()
    {
        var sessionPhone = State is PhoneWindowState.Waiting or PhoneWindowState.Live ? _session?.ClientId : null;
        IsMirrorLoop = PhoneMirrorLoop.IsLoop(sessionPhone, _viewers);
        _framesAllowed = State == PhoneWindowState.Live && !IsMirrorLoop;
        if (IsMirrorLoop)
            Frames.Reset();

        UpdateControlState();
    }

    private void EvaluateGlance()
    {
        CancelGlanceTimer();
        var live = State == PhoneWindowState.Live;
        var step = _glance.Update(live, _focused, _hovered, _hidden);
        if (!live)
            _inGlance = false;

        if (_glance.DueIn is { } due)
            _glanceTimer = _time.CreateTimer(_ => PostToUi(OnGlanceDue), null, due, Timeout.InfiniteTimeSpan);

        switch (step.Action)
        {
            case GlanceAction.EnterGlance:
                _inGlance = true;
                ResolveService()?.Tune(step.Fps, step.BitrateKbps);
                break;
            case GlanceAction.RestorePreset:
                _inGlance = false;
                if (ResolveService() is { } service)
                {
                    service.Tune(step.Fps, step.BitrateKbps);
                    service.RequestKeyframe();
                }

                break;
            case GlanceAction.StopIdle:
                _framesAllowed = false;
                if (ResolveService() is { } idleService)
                    idleService.StopAsync(IdleReason).FireAndForget("PhoneWindow.StopIdle");
                break;
        }
    }

    private void OnGlanceDue()
    {
        if (!_disposed)
            EvaluateGlance();
    }

    private void CancelGlanceTimer()
    {
        _glanceTimer?.Dispose();
        _glanceTimer = null;
    }

    partial void OnSelectedPresetChanged(string value)
    {
        if (_applyingSettings)
            return;

        var name = PhoneWindowPresets.Normalise(value);
        _settings = _settings with { Preset = name };
        QueueSave();

        if (State != PhoneWindowState.Live)
            return;

        // Sharpness (the long edge) applies to the next session; only frame rate and bitrate change now.
        var preset = PhoneWindowPresets.For(name);
        _glance.SetPreset(preset.Fps, preset.BitrateKbps);
        if (_inGlance)
            EvaluateGlance();
        else
            ResolveService()?.Tune(preset.Fps, preset.BitrateKbps);
    }

    partial void OnSelectedPhoneChanged(PhoneScreenPhone? value)
    {
        _applyingSettings = true;
        try
        {
            IsPinned = value is not null && _settings.Phones.TryGetValue(value.ClientId, out var bounds) && bounds.IsPinned;
        }
        finally
        {
            _applyingSettings = false;
        }

        OnPropertyChanged(nameof(SavedBounds));
    }

    partial void OnIsPinnedChanged(bool value)
    {
        if (_applyingSettings || CurrentPhoneId() is not { } id)
            return;

        // With no spot saved yet, a zero size keeps the pin: Resolve falls back for it and carries IsPinned over.
        // Not NaN, which System.Text.Json refuses, and that would lose every setting.
        SaveBoundsFor(id, _settings.Phones.TryGetValue(id, out var bounds)
            ? bounds with { IsPinned = value }
            : new PhoneWindowBounds(0, 0, 0, 0, value));
    }

    private void SaveBoundsFor(string clientId, PhoneWindowBounds bounds)
    {
        var phones = new Dictionary<string, PhoneWindowBounds>(_settings.Phones, StringComparer.Ordinal)
        {
            [clientId] = bounds,
        };
        _settings = _settings with { Phones = phones };
        OnPropertyChanged(nameof(SavedBounds));
        QueueSave();
    }

    private void QueueSave()
    {
        var snapshot = _settings;
        _lastSave = SaveAfterAsync(_lastSave, snapshot);
    }

    // Serialised so two quick changes can never land on disk out of order.
    private async Task SaveAfterAsync(Task previous, PhoneWindowSettings snapshot)
    {
        await previous;
        await _store.SaveAsync(snapshot);
    }

    private string? CurrentPhoneId() =>
        State is PhoneWindowState.Waiting or PhoneWindowState.Live && _session?.ClientId is { } sessionPhone
            ? sessionPhone
            : SelectedPhone?.ClientId;

    private PhoneScreenPhone? Find(string? clientId) =>
        clientId is null ? null : Phones.FirstOrDefault(p => string.Equals(p.ClientId, clientId, StringComparison.Ordinal));

    private IPhoneScreenService? ResolveService()
    {
        if (_disposed)
            return null;

        var service = _resolveService();
        Attach(service);
        return service;
    }

    private void Attach(IPhoneScreenService? service)
    {
        if (ReferenceEquals(service, _subscribed))
            return;

        if (_subscribed is not null)
        {
            _subscribed.StateChanged -= OnServiceStateChanged;
            _subscribed.FrameReady -= OnFrameReady;
        }

        _subscribed = service;
        if (service is not null)
        {
            service.StateChanged += OnServiceStateChanged;
            service.FrameReady += OnFrameReady;
        }
    }

    private void OnLocaleChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(MessageText));
        OnPropertyChanged(nameof(ControlLineText));
    }

    private void OnPhonesChanged()
    {
        OnPropertyChanged(nameof(ShowPhonePicker));
        OnPropertyChanged(nameof(ShowPhonePickerNow));
    }
}

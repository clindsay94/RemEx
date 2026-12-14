using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Views;

/// <summary>
/// The phone window (RemEx-lycq5, spec §6.1): a paired phone's screen, phone-shaped, aspect locked.
/// </summary>
/// <remarks>
/// <para>
/// <b>NO OWNER, AND NOTHING HERE MAY REACH FOR MainWindow.</b> It opens from the tray, the hotkey or a phone's
/// offer, often while RemEx sits in the tray after a <c>--minimized</c> start (docs/REGRESSION-GUARDS.md).
/// </para>
/// <para>
/// Position is physical and size logical (<see cref="TrayPlacement"/>). Placement goes through
/// <see cref="PhoneWindowPlacement.Resolve"/> on show, when the screen set changes and again just before each
/// debounced save, so a position on a monitor that has gone away is never written.
/// </para>
/// <para>
/// The aspect lock constrains a resize while it happens rather than correcting it afterwards, which flashed the
/// window large and snapped it back on every step (RemEx-lycq5.17). On Windows the <c>WM_SIZING</c> hook moves the
/// proposed rect to the aspect; elsewhere a drag is left alone and fitted once it settles.
/// </para>
/// </remarks>
public partial class PhoneWindow : Window
{
    internal static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(600);

    /// <summary>How long a resize without the Win32 hook must be still before it is fitted.</summary>
    internal static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(150);

    private const uint WmSizing = 0x0214;
    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;

    /// <summary>Every screen's work area and the primary's, in physical pixels.</summary>
    internal readonly record struct ScreenLayout(IReadOnlyList<PixelRect> WorkingAreas, PixelRect PrimaryWorkingArea, double PrimaryScaling);

    private readonly DispatcherTimer _saveTimer = new() { Interval = SaveDelay };
    private readonly DispatcherTimer _settleTimer = new() { Interval = SettleDelay };
    private readonly DispatcherTimer _inputTimer = new();
    private readonly PhonePointerMapper _pointer = new();
    private readonly PhoneKeyMapper _keys = new();
    private readonly PictureInputMethodClient _imeClient;
    private MouseButton? _pressedButton;
    private Size _chrome;
    private PhoneWindowViewModel? _viewModel;
    private Screens? _watchedScreens;
    private Size _lastClientSize;
    private Size? _resizeStartSize;
    private Size? _lastFitTarget;
    private Size? _lastSettleFrom;
    private bool _placed;
    private bool _fitting;
    private bool _sizeMoving;
    private bool _fitPending;
    private bool _focused;
    private bool _hovered;
    private bool _closeHandled;

    /// <summary>For the XAML previewer and the loader. Production uses the view-model overload.</summary>
    public PhoneWindow()
    {
        InitializeComponent();
        ReadScreens = ReadActualScreens;
        BeginMove = BeginMoveDrag;
        BeginResize = BeginResizeDrag;

        _saveTimer.Tick += OnSaveTimerTick;
        _settleTimer.Tick += OnSettleTimerTick;
        _inputTimer.Tick += OnInputTimerTick;
        Opened += OnOpened;
        Resized += OnResized;
        PositionChanged += (_, _) => ScheduleSave();
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        Body.SizeChanged += OnBodySizeChanged;

        // A no-op on every platform but Win32.
        Win32Properties.AddWndProcHookCallback(this, OnWndProc);

        // Input attaches to the picture only, never the window or the caption row (phase 2 constraint).
        _imeClient = new PictureInputMethodClient(Video);
        AttachPictureInput(attach: true);

        // Focusable="False" is not enough: a press focuses the nearest focusable ancestor, and that is this window.
        foreach (var navButton in new[] { BackButton, HomeButton, RecentsButton, NotificationsButton })
            navButton.AddHandler(PointerPressedEvent, OnControlRowButtonPressed, RoutingStrategies.Bubble, handledEventsToo: true);

        // The switch keeps focus until its click lands (losing it un-presses the button), then hands it back.
        ControlToggle.Click += OnControlToggleClick;
        PhoneBody.PointerPressed += OnBezelPointerPressed;
        foreach (var grip in ResizeGrips.Children)
            grip.PointerPressed += OnResizeGripPressed;

        CloseButton.Click += (_, _) => Close();
        // The restore button hides itself as it works; focus goes back to the picture rather than nowhere.
        ShowControlsButton.Click += (_, _) => FocusPicture();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        // With no system frame, Alt+F4 is ours to honour, and it must work in screen-only mode too.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        PointerEntered += (_, _) => SetHovered(true);
        PointerExited += (_, _) => SetHovered(false);
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public PhoneWindow(PhoneWindowViewModel viewModel) : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    /// <summary>Test seam: the input clock in milliseconds.</summary>
    internal Func<long> NowMs { get; set; } = () => Environment.TickCount64;

    /// <summary>Test seam: the screens placement is judged against.</summary>
    internal Func<ScreenLayout?> ReadScreens { get; set; }

    /// <summary>
    /// Whether a resize from outside is fitted once it settles. Off on Windows, where <c>WM_SIZING</c> holds the aspect
    /// during the drag; a test seam so the other platforms' path runs on Windows CI.
    /// </summary>
    internal bool FitsAfterSettle { get; set; } = !OperatingSystem.IsWindows();

    /// <summary>Test seam: starts the platform's move drag.</summary>
    internal Action<PointerPressedEventArgs> BeginMove { get; set; }

    /// <summary>Test seam: starts the platform's resize drag.</summary>
    internal Action<WindowEdge, PointerPressedEventArgs> BeginResize { get; set; }

    /// <summary>Places the window from its saved bounds, then shows it, so the OS never cascades it.</summary>
    internal void ShowPlaced()
    {
        _placed = ApplyPlacement(_viewModel?.SavedBounds);
        Show();
    }

    /// <summary>Re-checks the window against the screens that exist now; a vanished monitor moves it home.</summary>
    internal void HandleScreensChanged()
    {
        // A minimized window sits at (-32000, -32000) on Windows: nothing to judge until it is restored.
        if (WindowState == WindowState.Minimized)
            return;

        if (_viewModel is not null)
            ApplyPlacement(CurrentBounds(_viewModel), onlyIfMoved: true);

        ScheduleSave();
    }

    internal void ScheduleSave()
    {
        if (!IsVisible || _closeHandled || WindowState == WindowState.Minimized)
            return;

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes a pending save now.</summary>
    internal void FlushPendingSave()
    {
        if (!_saveTimer.IsEnabled)
            return;

        _saveTimer.Stop();
        SaveNow();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
        {
            PushAttention();
            // Restored: re-check and save the real spot, which a monitor change while minimized may have left off-screen.
            if (change.Property == WindowStateProperty && change.GetOldValue<WindowState>() == WindowState.Minimized)
                ScheduleSave();
        }
        else if (change.Property == ActualTransparencyLevelProperty && IsVisible)
            UpdateOpaqueBackground();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (!_placed)
            _placed = ApplyPlacement(_viewModel?.SavedBounds);

        _lastClientSize = ClientSize;
        _watchedScreens = Screens;
        if (_watchedScreens is not null)
            _watchedScreens.Changed += OnScreensChanged;

        UpdateOpaqueBackground();
        _focused = IsActive;
        PushAttention();
    }

    private void UpdateOpaqueBackground() => ApplyBackgroundFor(ActualTransparencyLevel);

    /// <summary>
    /// Linux without a compositor (and any platform that refuses the hint) gets an opaque window, same layout.
    /// Internal so a test can stand in for a platform that has no transparency.
    /// </summary>
    internal void ApplyBackgroundFor(WindowTransparencyLevel level)
    {
        // OpaqueColor, as MainWindow does: GlassBaseDark carries alpha on some palettes (RemEx-l2yqy).
        Background = level == WindowTransparencyLevel.None
            ? new SolidColorBrush(ThemeResources.OpaqueColor("GlassBaseDark", Color.FromRgb(0x0A, 0x0A, 0x10)))
            : Brushes.Transparent;
    }

    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(HandleScreensChanged);

    // Our own fits arrive as Application resizes, so they never re-enter here.
    private void OnResized(object? sender, WindowResizedEventArgs e)
    {
        if (!_fitting)
        {
            if (e.Reason == WindowResizeReason.DpiChange)
            {
                FitToAspect(e.ClientSize, WidthLed(_lastClientSize, e.ClientSize));
            }
            else if (IsUserResize(e))
            {
                // Inside the Win32 size loop WM_SIZING has already fitted this step; anywhere else, wait for stillness.
                _resizeStartSize ??= _lastClientSize;
                if (!_sizeMoving)
                {
                    _settleTimer.Stop();
                    _settleTimer.Start();
                }
            }
        }

        _lastClientSize = ClientSize;
        ScheduleSave();
    }

    // X11 reports an edge drag as Unspecified (Avalonia 12.1.1, X11Window.cs:688), and so does the window manager's
    // answer to our own fit. That answer is the size we asked for, so it does not count as the person resizing.
    private bool IsUserResize(WindowResizedEventArgs e) =>
        e.Reason == WindowResizeReason.User
        || (FitsAfterSettle && e.Reason == WindowResizeReason.Unspecified
            && !(_lastFitTarget is { } asked && Near(asked, e.ClientSize)));

    private static bool Near(Size a, Size b) => Math.Abs(a.Width - b.Width) < 1 && Math.Abs(a.Height - b.Height) < 1;

    private void OnSettleTimerTick(object? sender, EventArgs e)
    {
        _settleTimer.Stop();
        FinishResize();
    }

    /// <summary>Test seam: what the settle timer does when it fires, without waiting for it.</summary>
    internal void SettleNow()
    {
        if (_settleTimer.IsEnabled)
            OnSettleTimerTick(this, EventArgs.Empty);
    }

    internal bool SettlePending => _settleTimer.IsEnabled;

    private void FinishResize()
    {
        var widthLed = _resizeStartSize is not { } start || WidthLed(start, ClientSize);
        var fit = _fitPending || _resizeStartSize is not null;
        _resizeStartSize = null;
        _fitPending = false;
        if (fit)
            FitToAspect(ClientSize, widthLed, settling: true);
    }

    private static bool WidthLed(Size before, Size after) =>
        Math.Abs(after.Width - before.Width) >= Math.Abs(after.Height - before.Height);

    // A programmatic fit during a drag would fight the pointer, so it waits for the drag to end.
    private void RequestFit(bool widthLed)
    {
        if (_sizeMoving || _settleTimer.IsEnabled)
        {
            _fitPending = true;
            return;
        }

        FitToAspect(ClientSize, widthLed);
    }

    internal nint OnWndProc(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmEnterSizeMove:
                _sizeMoving = true;
                break;
            case WmExitSizeMove:
                _sizeMoving = false;
                Dispatcher.UIThread.Post(FinishResize);
                break;
            case WmSizing when lParam != 0 && Enum.IsDefined((PhoneSizingEdge)(int)wParam):
                ConstrainSizing((PhoneSizingEdge)(int)wParam, lParam);
                break;
        }

        // Unhandled: Avalonia and DefWindowProc still see every message, and WM_SIZING's answer is theirs.
        return 0;
    }

    private void ConstrainSizing(PhoneSizingEdge edge, nint rectPointer)
    {
        if (_viewModel is null)
            return;

        var rect = Marshal.PtrToStructure<Win32Rect>(rectPointer);
        var frame = FrameSize is { } outer
            ? new Size(Math.Max(0, outer.Width - ClientSize.Width), Math.Max(0, outer.Height - ClientSize.Height))
            : default;
        var adjusted = PhoneWindowSizing.Sizing(
            new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top), edge, RenderScaling,
            _viewModel.AspectRatio, frame, _chrome, new Size(MinWidth, MinHeight), MaxLogicalSize());
        Marshal.StructureToPtr(new Win32Rect(adjusted.X, adjusted.Y, adjusted.Right, adjusted.Bottom), rectPointer, fDeleteOld: false);
    }

    // The toolbar, control row, navigation row and screen-only gutter come and go: grow or shrink the window by
    // them instead of letterboxing the picture.
    private void OnBodySizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
            return;

        var chrome = new Size(
            Math.Max(0, ClientSize.Width - e.NewSize.Width), Math.Max(0, ClientSize.Height - e.NewSize.Height));
        if (Math.Abs(chrome.Width - _chrome.Width) < 0.5 && Math.Abs(chrome.Height - _chrome.Height) < 0.5)
            return;

        _chrome = chrome;
        RequestFit(widthLed: true);
    }

    private void OnBezelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || (e.Source is Visual source && (source == Screen || Screen.IsVisualAncestorOf(source))))
            return;

        BeginMove(e);
    }

    private void OnResizeGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || (sender as Control)?.Tag is not string tag || !Enum.TryParse<WindowEdge>(tag, out var edge))
            return;

        e.Handled = true;
        BeginResize(edge, e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F4 && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PhoneWindowViewModel.AspectRatio):
                // A rotation keeps the height and turns the width.
                RequestFit(widthLed: false);
                break;
            case nameof(PhoneWindowViewModel.ShowVideo) when _viewModel is { ShowVideo: false }:
                Video.Clear();
                break;
            // Also lifts a held touch when the picture goes away: ShowVideo false always leaves ControlState not Active.
            case nameof(PhoneWindowViewModel.ControlState) when _viewModel is { ControlState: not PhoneControlState.Active }:
                CancelInput();
                break;
        }
    }

    private void OnControlRowButtonPressed(object? sender, PointerPressedEventArgs e) => FocusPicture();

    private void OnControlToggleClick(object? sender, RoutedEventArgs e) => FocusPicture();

    private void FocusPicture()
    {
        if (Video.IsEffectivelyVisible)
            Video.Focus();
    }

    private void AttachPictureInput(bool attach)
    {
        if (attach)
        {
            Video.PointerPressed += OnVideoPointerPressed;
            Video.PointerMoved += OnVideoPointerMoved;
            Video.PointerReleased += OnVideoPointerReleased;
            Video.PointerCaptureLost += OnVideoPointerCaptureLost;
            Video.PointerWheelChanged += OnVideoPointerWheelChanged;
            Video.KeyDown += OnVideoKeyDown;
            Video.KeyUp += OnVideoKeyUp;
            Video.TextInput += OnVideoTextInput;
            Video.TextInputMethodClientRequested += OnVideoTextInputMethodClientRequested;
            Video.LostFocus += OnVideoLostFocus;
        }
        else
        {
            Video.PointerPressed -= OnVideoPointerPressed;
            Video.PointerMoved -= OnVideoPointerMoved;
            Video.PointerReleased -= OnVideoPointerReleased;
            Video.PointerCaptureLost -= OnVideoPointerCaptureLost;
            Video.PointerWheelChanged -= OnVideoPointerWheelChanged;
            Video.KeyDown -= OnVideoKeyDown;
            Video.KeyUp -= OnVideoKeyUp;
            Video.TextInput -= OnVideoTextInput;
            Video.TextInputMethodClientRequested -= OnVideoTextInputMethodClientRequested;
            Video.LostFocus -= OnVideoLostFocus;
        }
    }

    // A key that went down here and comes up elsewhere never reaches KeyUp, so forget what is held.
    private void OnVideoLostFocus(object? sender, FocusChangedEventArgs e) => _keys.Reset();

    private void OnActivated(object? sender, EventArgs e)
    {
        _pointer.WindowActivated(NowMs());
        if (Video.IsEffectivelyVisible)
            Video.Focus();

        SetFocused(true);
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        CancelInput();
        SetFocused(false);
    }

    private void CancelInput()
    {
        _pressedButton = null;
        Send(_pointer.Cancel());
        _keys.Reset();
        _inputTimer.Stop();
    }

    private bool TryGetPicture(out PhonePicture picture)
    {
        picture = default;
        if (Video.PresentedSize is not { } size)
            return false;

        picture = new PhonePicture(Video.Bounds.Width, Video.Bounds.Height, size.Width, size.Height);
        return true;
    }

    // Mapped against the picture painted now, which can trail the newest frame across a rotation.
    private bool Send(PhoneScreenInput? input) =>
        input is not null && _viewModel is { } viewModel
        && viewModel.TrySend(input, Video.PresentedSize is { } painted ? (painted.Width, painted.Height) : null);

    private void SendPointer(PhoneScreenInput? input)
    {
        if (input is not null && !Send(input) && input is { Kind: PhoneScreenInputKinds.Touch, Phase: PhoneScreenTouchPhases.Move })
            _pointer.MoveRefused();
    }

    private void OnVideoPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Video.Focus(NavigationMethod.Pointer);
        var point = e.GetCurrentPoint(Video);
        PhonePointerButton? button = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => PhonePointerButton.Left,
            PointerUpdateKind.RightButtonPressed => PhonePointerButton.Right,
            PointerUpdateKind.MiddleButtonPressed => PhonePointerButton.Middle,
            PointerUpdateKind.XButton1Pressed => PhonePointerButton.XButton1,
            PointerUpdateKind.XButton2Pressed => PhonePointerButton.XButton2,
            _ => null,
        };
        if (_pressedButton is not null || button is not { } pressed || _viewModel is not { ControlState: PhoneControlState.Active } viewModel
            || !TryGetPicture(out var picture))
            return;

        // A button set to Nothing is left to the rest of the window, as if it were not mapped at all.
        _pointer.Buttons = viewModel.MouseButtons;
        if (pressed != PhonePointerButton.Left && _pointer.Buttons.For(pressed) == PhoneMouseAction.Nothing)
            return;

        _pressedButton = pressed switch
        {
            PhonePointerButton.Right => MouseButton.Right,
            PhonePointerButton.Middle => MouseButton.Middle,
            PhonePointerButton.XButton1 => MouseButton.XButton1,
            PhonePointerButton.XButton2 => MouseButton.XButton2,
            _ => MouseButton.Left,
        };
        e.Handled = true;
        if (_pointer.Press(pressed, point.Position.X, point.Position.Y, picture, NowMs()) is { } down && !Send(down))
        {
            // Nothing is held on the phone, so no move or up may follow.
            _pointer.ForgetPress();
            _pressedButton = null;
            return;
        }

        // Captured, so a drag that leaves the picture keeps going along its edge.
        e.Pointer.Capture(Video);
        ArmInputTimer();
    }

    private void OnVideoPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedButton is null)
            return;

        if (!TryGetPicture(out var picture))
        {
            CancelInput();
            return;
        }

        var position = e.GetPosition(Video);
        SendPointer(_pointer.Move(position.X, position.Y, picture, NowMs()));
        ArmInputTimer();
    }

    private void OnVideoPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // The mapper tracks one press; only the button that started it ends it.
        if (_pressedButton is not { } pressed || e.InitialPressMouseButton != pressed)
            return;

        _pressedButton = null;
        var position = e.GetPosition(Video);
        if (!TryGetPicture(out var picture))
            Send(_pointer.Cancel());
        else if (_pointer.Release(position.X, position.Y, picture, NowMs()) is { } input && !Send(input)
                 && input is { Kind: PhoneScreenInputKinds.Touch })
            // An up refused (a rotation mid-drag) must still lift the finger.
            Send(input with { Phase = PhoneScreenTouchPhases.Cancel });

        e.Pointer.Capture(null);
        e.Handled = true;
        ArmInputTimer();
    }

    private void OnVideoPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_pressedButton is null)
            return;

        _pressedButton = null;
        Send(_pointer.Cancel());
        _inputTimer.Stop();
    }

    private void OnVideoPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_viewModel?.ControlState != PhoneControlState.Active || !TryGetPicture(out var picture))
            return;

        var position = e.GetPosition(Video);
        var ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        _pointer.Wheel(position.X, position.Y, e.Delta.Y, ctrl, picture, NowMs());
        e.Handled = true;
        ArmInputTimer();
    }

    private void ArmInputTimer()
    {
        _inputTimer.Stop();
        if (_pointer.DueMs is not { } due)
            return;

        _inputTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, due - NowMs()));
        _inputTimer.Start();
    }

    private void OnInputTimerTick(object? sender, EventArgs e)
    {
        _inputTimer.Stop();
        var now = NowMs();
        while (_pointer.Elapsed(now) is { } input)
            SendPointer(input);

        ArmInputTimer();
    }

    private void OnVideoKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is not { } viewModel)
            return;

        var key = ToPhoneKey(e.Key);
        var result = _keys.KeyDown(
            key,
            shift: (e.KeyModifiers & KeyModifiers.Shift) != 0,
            ctrl: (e.KeyModifiers & KeyModifiers.Control) != 0,
            alt: (e.KeyModifiers & KeyModifiers.Alt) != 0);

        switch (result.Action)
        {
            case PhoneKeyAction.LeavePicture:
                // Screen-only hides the toolbar, and Tab belongs to the phone: the restore button is the only way out.
                e.Handled = viewModel.IsScreenOnly
                    ? ShowControlsButton.Focus(NavigationMethod.Tab)
                    : PinButton.Focus(NavigationMethod.Tab);
                break;
            case PhoneKeyAction.Send:
                // Unsent while control is off or paused, Tab still moves focus and Escape still does nothing. While
                // control is on, Tab belongs to the phone even when this one was refused, so focus never wanders off.
                e.Handled = (result.Input is not null && viewModel.TrySend(result.Input))
                    || (key == PhoneKey.Tab && viewModel.ControlState == PhoneControlState.Active);
                break;
            case PhoneKeyAction.Paste when viewModel.ControlState == PhoneControlState.Active:
                viewModel.PasteAsync().FireAndForget("PhoneWindow.Paste");
                e.Handled = true;
                break;
            case PhoneKeyAction.Swallow when viewModel.ControlState == PhoneControlState.Active:
                e.Handled = true;
                break;
        }
    }

    private void OnVideoKeyUp(object? sender, KeyEventArgs e) => _keys.KeyUp(ToPhoneKey(e.Key));

    private void OnVideoTextInput(object? sender, TextInputEventArgs e)
    {
        if (_viewModel is not { ControlState: PhoneControlState.Active } viewModel)
            return;

        foreach (var input in _keys.Text(e.Text))
        {
            if (!viewModel.TrySend(input))
                break;
        }

        e.Handled = true;
    }

    private void OnVideoTextInputMethodClientRequested(object? sender, TextInputMethodClientRequestedEventArgs e) =>
        e.Client = _imeClient;

    private static PhoneKey ToPhoneKey(Key key) => key switch
    {
        Key.Enter => PhoneKey.Enter,
        Key.Back => PhoneKey.Backspace,
        Key.Delete => PhoneKey.Delete,
        Key.Left => PhoneKey.Left,
        Key.Right => PhoneKey.Right,
        Key.Up => PhoneKey.Up,
        Key.Down => PhoneKey.Down,
        Key.Tab => PhoneKey.Tab,
        Key.Escape => PhoneKey.Escape,
        Key.F6 => PhoneKey.F6,
        Key.V => PhoneKey.V,
        Key.K => PhoneKey.K,
        Key.C => PhoneKey.C,
        Key.F => PhoneKey.F,
        _ => PhoneKey.Other,
    };

    private void FitToAspect(Size requested, bool widthLed, bool settling = false)
    {
        if (_viewModel is null || requested.Width <= 0 || requested.Height <= 0)
            return;

        var fit = PhoneWindowSizing.Fit(
            requested, _viewModel.AspectRatio, widthLed, _chrome, new Size(MinWidth, MinHeight), MaxLogicalSize());
        if (Near(fit, requested))
            return;

        // A window manager that put the window straight back where the last settle fit started would refuse this
        // one too; asking again on every settle would loop forever.
        if (settling)
        {
            if (_lastSettleFrom is { } from && Near(from, requested))
                return;

            _lastSettleFrom = requested;
        }

        _lastFitTarget = fit;
        _fitting = true;
        try
        {
            Width = fit.Width;
            Height = fit.Height;
        }
        finally
        {
            _fitting = false;
        }
    }

    private Size MaxLogicalSize()
    {
        try
        {
            var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen is not null && screen.Scaling > 0)
                return new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling);
        }
        catch (ObjectDisposedException)
        {
            // Closing; nothing to fit against.
        }

        return new Size(double.PositiveInfinity, double.PositiveInfinity);
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        SaveNow();
    }

    private void SaveNow()
    {
        if (_viewModel is null || WindowState == WindowState.Minimized)
            return;

        var bounds = CurrentBounds(_viewModel);
        if (ReadScreens() is { } layout)
        {
            var resolved = PhoneWindowPlacement.Resolve(
                bounds, layout.WorkingAreas, layout.PrimaryWorkingArea, layout.PrimaryScaling, _viewModel.AspectRatio);
            if (resolved != bounds)
            {
                Apply(resolved);
                bounds = resolved;
            }
        }

        _viewModel.RememberBounds(bounds);
    }

    private bool ApplyPlacement(PhoneWindowBounds? saved, bool onlyIfMoved = false)
    {
        if (_viewModel is null || ReadScreens() is not { } layout)
            return false;

        var resolved = PhoneWindowPlacement.Resolve(
            saved, layout.WorkingAreas, layout.PrimaryWorkingArea, layout.PrimaryScaling, _viewModel.AspectRatio);
        if (!onlyIfMoved || resolved != saved)
            Apply(resolved);

        return true;
    }

    private void Apply(PhoneWindowBounds bounds)
    {
        _fitting = true;
        try
        {
            Position = new PixelPoint((int)Math.Round(bounds.X), (int)Math.Round(bounds.Y));
            Width = bounds.Width;
            Height = bounds.Height;
        }
        finally
        {
            _fitting = false;
        }
    }

    private PhoneWindowBounds CurrentBounds(PhoneWindowViewModel viewModel)
    {
        var size = ClientSize.Width > 0 && ClientSize.Height > 0 ? ClientSize : new Size(Width, Height);
        return new PhoneWindowBounds(Position.X, Position.Y, size.Width, size.Height, viewModel.IsPinned);
    }

    private ScreenLayout? ReadActualScreens()
    {
        var screens = Screens;
        if (screens is null || screens.All.Count == 0)
            return null;

        var primary = screens.Primary ?? screens.All[0];
        return new ScreenLayout(screens.All.Select(s => s.WorkingArea).ToList(), primary.WorkingArea, primary.Scaling);
    }

    private void SetFocused(bool focused)
    {
        _focused = focused;
        PushAttention();
    }

    private void SetHovered(bool hovered)
    {
        _hovered = hovered;
        PushAttention();
    }

    private void PushAttention() =>
        _viewModel?.SetAttention(_focused, _hovered, hidden: !IsVisible || WindowState == WindowState.Minimized);

    // EVERY CLOSE STOPS THE SESSION, whoever called Close(). IsProgrammatic is not a safe signal: the drawn
    // close button and Alt+F4 both call Window.Close() themselves (docs/REGRESSION-GUARDS.md, the routine
    // countdown's close rule).
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeHandled)
            return;

        FlushPendingSave();
        _closeHandled = true;
        CancelInput();
        _viewModel?.CloseAsync().FireAndForget("PhoneWindow.Close");
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        _settleTimer.Stop();
        CancelInput();
        AttachPictureInput(attach: false);
        if (_watchedScreens is not null)
            _watchedScreens.Changed -= OnScreensChanged;

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        // The view model outlives this window. A closed window's surface left on the shared mailbox takes
        // every frame before the next window's surface can, and that window stays black.
        Video.Mailbox = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Win32Rect(int Left, int Top, int Right, int Bottom);

    /// <summary>
    /// Keeps the input method on while the picture has focus: Win32 disables IMM for a focused control that offers
    /// no client, and Hindi (a shipped locale) is typed through one. No preedit, no surrounding text: committed
    /// text arrives as TextInput, and nothing on the phone is read back.
    /// </summary>
    private sealed class PictureInputMethodClient(Visual picture) : TextInputMethodClient
    {
        public override Visual TextViewVisual => picture;

        public override bool SupportsPreedit => false;

        public override bool SupportsSurroundingText => false;

        public override string SurroundingText => string.Empty;

        public override Rect CursorRectangle => new(0, 0, 1, 1);

        public override TextSelection Selection
        {
            get => default;
            set { }
        }
    }
}

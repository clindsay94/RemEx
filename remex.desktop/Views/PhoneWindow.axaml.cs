using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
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
/// </remarks>
public partial class PhoneWindow : Window
{
    internal static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(600);

    /// <summary>Every screen's work area and the primary's, in physical pixels.</summary>
    internal readonly record struct ScreenLayout(IReadOnlyList<PixelRect> WorkingAreas, PixelRect PrimaryWorkingArea, double PrimaryScaling);

    private readonly DispatcherTimer _saveTimer = new() { Interval = SaveDelay };
    private readonly DispatcherTimer _inputTimer = new();
    private readonly PhonePointerMapper _pointer = new();
    private readonly PhoneKeyMapper _keys = new();
    private readonly PictureInputMethodClient _imeClient;
    private MouseButton? _pressedButton;
    private double _chromeHeight;
    private PhoneWindowViewModel? _viewModel;
    private Screens? _watchedScreens;
    private Size _lastClientSize;
    private bool _placed;
    private bool _fitting;
    private bool _focused;
    private bool _hovered;
    private bool _closeHandled;

    /// <summary>For the XAML previewer and the loader. Production uses the view-model overload.</summary>
    public PhoneWindow()
    {
        InitializeComponent();

        // Same reason and same lookup as MainWindow: Material's drawn decorations put an opaque paper
        // underlay over the window, and a missing theme would fail silently (Themes/Chrome/WindowChrome.axaml).
        if (!Resources.TryGetResource("BackdropSafeWindowDecorations", ActualThemeVariant, out var decorations)
            || decorations is not ControlTheme decorationsTheme)
        {
            throw new InvalidOperationException(
                "Themes/Chrome/WindowChrome.axaml did not supply BackdropSafeWindowDecorations.");
        }

        WindowDecorationsTheme = decorationsTheme;
        ReadScreens = ReadActualScreens;

        _saveTimer.Tick += OnSaveTimerTick;
        _inputTimer.Tick += OnInputTimerTick;
        Opened += OnOpened;
        Resized += OnResized;
        PositionChanged += (_, _) => ScheduleSave();
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        ChromeHost.SizeChanged += OnChromeHostSizeChanged;

        // Input attaches to the picture only, never the window or the caption row (phase 2 constraint).
        _imeClient = new PictureInputMethodClient(Video);
        AttachPictureInput(attach: true);

        // Focusable="False" is not enough: a press focuses the nearest focusable ancestor, and that is this window.
        foreach (var navButton in new[] { BackButton, HomeButton, RecentsButton, NotificationsButton })
            navButton.AddHandler(PointerPressedEvent, OnControlRowButtonPressed, RoutingStrategies.Bubble, handledEventsToo: true);

        // The switch keeps focus until its click lands (losing it un-presses the button), then hands it back.
        ControlToggle.Click += OnControlToggleClick;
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

    /// <summary>Places the window from its saved bounds, then shows it, so the OS never cascades it.</summary>
    internal void ShowPlaced()
    {
        _placed = ApplyPlacement(_viewModel?.SavedBounds);
        Show();
    }

    /// <summary>Re-checks the window against the screens that exist now; a vanished monitor moves it home.</summary>
    internal void HandleScreensChanged()
    {
        if (_viewModel is not null)
            ApplyPlacement(CurrentBounds(_viewModel), onlyIfMoved: true);

        ScheduleSave();
    }

    internal void ScheduleSave()
    {
        if (!IsVisible || _closeHandled)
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
            PushAttention();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (!_placed)
            _placed = ApplyPlacement(_viewModel?.SavedBounds);

        _lastClientSize = ClientSize;
        _watchedScreens = Screens;
        if (_watchedScreens is not null)
            _watchedScreens.Changed += OnScreensChanged;

        _focused = IsActive;
        PushAttention();
    }

    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(HandleScreensChanged);

    // The person dragged an edge (or the DPI changed): keep the video area at the stream's aspect. Our own
    // correction arrives as an Application resize, so it never re-enters here.
    private void OnResized(object? sender, WindowResizedEventArgs e)
    {
        if (!_fitting && e.Reason is WindowResizeReason.User or WindowResizeReason.DpiChange)
        {
            var widthLed = Math.Abs(e.ClientSize.Width - _lastClientSize.Width)
                >= Math.Abs(e.ClientSize.Height - _lastClientSize.Height);
            FitToAspect(e.ClientSize, widthLed);
        }

        _lastClientSize = ClientSize;
        ScheduleSave();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PhoneWindowViewModel.AspectRatio):
                // A rotation keeps the height and turns the width.
                FitToAspect(ClientSize, widthLed: false);
                break;
            case nameof(PhoneWindowViewModel.ShowVideo) when _viewModel is { ShowVideo: false }:
                Video.Clear();
                break;
            case nameof(PhoneWindowViewModel.ControlState) when _viewModel is { ControlState: not PhoneControlState.Active }:
                CancelInput();
                break;
        }
    }

    // The control row comes and goes with the session: grow the window by it instead of letterboxing the picture.
    private void OnChromeHostSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Height - _chromeHeight) < 0.5)
            return;

        _chromeHeight = e.NewSize.Height;
        FitToAspect(ClientSize, widthLed: true);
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
        _pointer.Cancel();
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

    private void Send(PhoneScreenInput? input)
    {
        // Mapped against the picture painted now, which can trail the newest frame across a rotation.
        if (input is not null)
            _viewModel?.TrySend(input, Video.PresentedSize is { } painted ? (painted.Width, painted.Height) : null);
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
            _ => null,
        };
        if (_pressedButton is not null || button is not { } pressed || _viewModel?.ControlState != PhoneControlState.Active
            || !TryGetPicture(out var picture))
            return;

        _pressedButton = pressed switch
        {
            PhonePointerButton.Right => MouseButton.Right,
            PhonePointerButton.Middle => MouseButton.Middle,
            _ => MouseButton.Left,
        };
        _pointer.Press(pressed, point.Position.X, point.Position.Y, picture, NowMs());
        e.Pointer.Capture(Video);
        e.Handled = true;
        ArmInputTimer();
    }

    private void OnVideoPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedButton is null)
            return;

        var position = e.GetPosition(Video);
        _pointer.Move(position.X, position.Y);
        ArmInputTimer();
    }

    private void OnVideoPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // The mapper tracks one press; only the button that started it ends it.
        if (_pressedButton is not { } pressed || e.InitialPressMouseButton != pressed)
            return;

        _pressedButton = null;
        var position = e.GetPosition(Video);
        if (TryGetPicture(out var picture))
            Send(_pointer.Release(position.X, position.Y, picture, NowMs()));
        else
            _pointer.Cancel();

        e.Pointer.Capture(null);
        e.Handled = true;
        ArmInputTimer();
    }

    private void OnVideoPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_pressedButton is null)
            return;

        _pressedButton = null;
        _pointer.Cancel();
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
            Send(input);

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
                e.Handled = PinButton.Focus(NavigationMethod.Tab);
                break;
            case PhoneKeyAction.Send:
                // Unsent (control off or paused), Tab still moves focus and Escape still does nothing.
                e.Handled = result.Input is not null && viewModel.TrySend(result.Input);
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
        _ => PhoneKey.Other,
    };

    private void FitToAspect(Size requested, bool widthLed)
    {
        if (_viewModel is null || requested.Width <= 0 || requested.Height <= 0)
            return;

        var fit = PhoneWindowSizing.Fit(
            requested, _viewModel.AspectRatio, widthLed, ChromeHost.Bounds.Height,
            new Size(MinWidth, MinHeight), MaxLogicalSize());
        if (Math.Abs(fit.Width - requested.Width) < 1 && Math.Abs(fit.Height - requested.Height) < 1)
            return;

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
        if (_viewModel is null)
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
    // caption's X calls Window.Close() itself (docs/REGRESSION-GUARDS.md, the routine countdown's close rule).
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeHandled)
            return;

        FlushPendingSave();
        _closeHandled = true;
        _viewModel?.CloseAsync().FireAndForget("PhoneWindow.Close");
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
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

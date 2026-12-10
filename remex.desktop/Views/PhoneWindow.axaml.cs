using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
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
        Opened += OnOpened;
        Resized += OnResized;
        PositionChanged += (_, _) => ScheduleSave();
        Activated += (_, _) => SetFocused(true);
        Deactivated += (_, _) => SetFocused(false);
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
        }
    }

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
        if (_watchedScreens is not null)
            _watchedScreens.Changed -= OnScreensChanged;

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        // The view model outlives this window. A closed window's surface left on the shared mailbox takes
        // every frame before the next window's surface can, and that window stays black.
        Video.Mailbox = null;
    }
}

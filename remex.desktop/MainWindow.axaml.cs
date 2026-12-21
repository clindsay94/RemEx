using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Remex.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Remex.Core.Models;

namespace Remex.Desktop;

public partial class MainWindow : Window
{
    private ThemeService? _themeService;
    private ColorSourceCoordinator? _colorSources;

    // Mica (RemEx-rq0xl): set by OnCustomizationApplied's Mica branch when the window has no
    // platform handle yet (startup — settings are applied before Opened fires) and consumed once
    // the handle exists. Cleared whenever a later apply leaves Mica, so a pick made before Opened
    // fires can never overwrite a subsequent, real pick of something else.
    private bool _micaPending;
    private string? _previousBackgroundMaterial;

    // The light/dark answer the Mica backdrop was last successfully requested with, or null when
    // Mica is not the applied material or no request has landed yet (perf audit P3-68).
    private bool? _micaAppliedDark;

    // RemEx-pp4cm.6: the last normal bounds (desktop pixels) and maximized flag, kept apart from the
    // live window so a minimize or a maximize never overwrites where un-maximizing should land.
    private readonly DashboardLayoutService? _layout;
    private PixelRect? _normalBounds;
    private bool _isMaximized;

    internal bool WasMaximized => _isMaximized;
    private bool _placementTracking;
    private DispatcherTimer? _placementSaveTimer;
    private static readonly TimeSpan PlacementSaveDelay = TimeSpan.FromMilliseconds(500);

    public MainWindow()
    {
        InitializeComponent();

        // THE ACRYLIC BACKDROP DEPENDS ON THIS LINE (RemEx-c437b). Without it the window
        // keeps Material.Avalonia's decorations theme, whose underlay is an opaque sheet over the
        // OS backdrop — the app then renders a flat surface while reporting that Acrylic is active.
        // Themes/Chrome/WindowChrome.axaml carries the diagnosis and why nothing lighter reaches it.
        // Assigned here rather than as a Window attribute because the theme arrives in a merged
        // resource dictionary, which only exists once InitializeComponent has run.
        // TryGetResource, NOT the Resources indexer. The indexer does not search
        // MergedDictionaries, so it returns null for a key that is plainly there — and because
        // WindowDecorationsTheme is a nullable ControlTheme, assigning that null is not an error.
        // The window then quietly keeps Material's decorations and the backdrop stays dead, which
        // is the same shape of silent failure this whole bug was. Missing means broken, so throw.
        if (!Resources.TryGetResource("BackdropSafeWindowDecorations", ActualThemeVariant, out var decorations)
            || decorations is not ControlTheme decorationsTheme)
        {
            throw new InvalidOperationException(
                "Themes/Chrome/WindowChrome.axaml did not supply BackdropSafeWindowDecorations. " +
                "Without it the OS backdrop is covered by Material's opaque decorations underlay.");
        }

        WindowDecorationsTheme = decorationsTheme;

        _layout = App.Services.GetService<DashboardLayoutService>(); // optional service

        // FIT THE FIRST SIZE TO THE SCREEN (3.0 comb, window-min-size). The XAML asks for 1200x800,
        // CenterScreen; on a 1366x768 laptop that is taller than the working area, so the title bar
        // and its window buttons could start off-screen. Clamped here, before the window is shown,
        // so CenterScreen centres the size that will actually be used. Only when there are no saved
        // bounds that still fit today's screens (RemEx-pp4cm.6).
        if (!TryRestorePlacement() && Screens.Primary is { } primary)
        {
            var fitted = FitStartSize(
                new Size(Width, Height),
                primary.WorkingArea.Size.ToSize(primary.Scaling),
                new Size(MinWidth, MinHeight));
            Width = fitted.Width;
            Height = fitted.Height;
        }

        // RemEx-5253o: belt-and-braces exit for any future path into FullScreen (the chrome's own
        // fullscreen button is gated off non-macOS in WindowChrome.axaml, but Remote Desktop's
        // immersive mode or an OS shortcut could still land here). Registered on the Tunnel phase so
        // it always runs before the Escape KeyBinding below fires DismissOverlaysCommand — exiting
        // FullScreen takes priority over that key press, and e.Handled=true stops the bubble phase
        // from also dismissing overlays on the same keystroke. When not in FullScreen this handler
        // is a no-op and Escape reaches DismissOverlaysCommand exactly as before.
        AddHandler(KeyDownEvent, OnEscapeExitsFullScreen, RoutingStrategies.Tunnel);

        // Mica (RemEx-rq0xl): settings are applied (see below) before this window has ever opened,
        // so the first Mica apply always finds no platform handle and sets _micaPending. This is
        // the retry once the handle exists — unconditional, unlike the _colorSources block below,
        // because Mica must not depend on that optional service being registered.
        Opened += (_, _) =>
        {
            CapturePlacement();
            _placementTracking = true;

            if (_micaPending && OperatingSystem.IsWindows())
            {
                _micaPending = false;
                var dark = ActualThemeVariant == ThemeVariant.Dark;
                if (MicaBackdrop.TryApply(this, dark))
                    _micaAppliedDark = dark;
            }
        };
        PositionChanged += (_, _) => SchedulePlacementSave();

        _themeService = App.Services.GetService<ThemeService>(); // optional service
        if (_themeService is not null)
        {
            _themeService.CustomizationApplied += OnCustomizationApplied;

            if (App.Services.GetService<DashboardLayoutService>() is { CurrentProfile.Customization: { } settings }) // optional service
            {
                OnCustomizationApplied(settings);
            }
        }

        _colorSources = App.Services.GetService<ColorSourceCoordinator>(); // optional, like the theme service
        if (_colorSources is not null)
        {
            Opened += (_, _) =>
            {
                _colorSources.Start();
                _colorSources.SetWindowVisible(IsVisible && WindowState != WindowState.Minimized);
            };
            Activated += (_, _) => _colorSources.PollNow();
        }
    }

    /// <summary>
    /// The window's starting size: what the XAML asks for, shrunk to fit the screen's working area
    /// (the desktop minus the taskbar), but never below the window's minimum size.
    /// </summary>
    /// <remarks>
    /// The minimum wins over the working area on purpose: below it the shell's layout breaks, and a
    /// window slightly larger than a tiny screen can still be moved, while a broken layout cannot be
    /// fixed by the user.
    /// </remarks>
    internal static Size FitStartSize(Size requested, Size workingArea, Size minimum)
    {
        var width = Math.Max(minimum.Width, Math.Min(requested.Width, workingArea.Width));
        var height = Math.Max(minimum.Height, Math.Min(requested.Height, workingArea.Height));
        return new Size(width, height);
    }

    /// <summary>
    /// Applies the profile's saved bounds when <see cref="WindowPlacementRules.Resolve"/> says they still
    /// fit today's screens. False leaves the XAML's default size and CenterScreen in place.
    /// </summary>
    /// <remarks>Under Wayland a window cannot place itself, so only the size takes effect there.</remarks>
    private bool TryRestorePlacement()
    {
        var screens = Screens.All.Select(s => new ScreenArea(s.WorkingArea, s.Scaling)).ToList();
        var placement = WindowPlacementRules.Resolve(
            _layout?.CurrentProfile.MainWindowPlacement, screens, new Size(MinWidth, MinHeight));
        if (placement is not { } restored)
            return false;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = restored.Bounds.Position;
        Width = restored.SizeInDips.Width;
        Height = restored.SizeInDips.Height;
        if (restored.IsMaximized)
            WindowState = WindowState.Maximized;

        _normalBounds = restored.Bounds;
        _isMaximized = restored.IsMaximized;
        return true;
    }

    private void SchedulePlacementSave()
    {
        if (!_placementTracking || _layout is null)
            return;

        if (_placementSaveTimer is null)
        {
            _placementSaveTimer = new DispatcherTimer { Interval = PlacementSaveDelay };
            _placementSaveTimer.Tick += (_, _) =>
            {
                _placementSaveTimer.Stop();
                SavePlacement();
            };
        }

        // Restarted on every move or resize, so a drag saves once, after it settles.
        _placementSaveTimer.Stop();
        _placementSaveTimer.Start();
    }

    // Read once the state has settled rather than on each event: mid-maximize the client size can
    // change before WindowState does, and that size must not become the normal bounds.
    private void CapturePlacement()
    {
        switch (WindowState)
        {
            case WindowState.Normal:
                var captured = WindowPlacementRules.Capture(Position, ClientSize, DesktopScaling, isMaximized: false);
                _normalBounds = new PixelRect(captured.X, captured.Y, captured.Width, captured.Height);
                _isMaximized = false;
                break;
            case WindowState.Maximized:
                _isMaximized = true;
                break;
        }
    }

    /// <summary>
    /// Queues the window's current placement into the profile through the layout service's debounced save.
    /// Called on close and by <see cref="App.ShutdownApplication"/>, which flushes it before exiting.
    /// </summary>
    internal void SavePlacement()
    {
        _placementSaveTimer?.Stop();
        if (_layout is null || !_placementTracking)
            return;

        CapturePlacement();
        if (_normalBounds is not { } bounds)
            return;

        var placement = new WindowPlacement
        {
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height,
            IsMaximized = _isMaximized,
        };
        if (placement == _layout.CurrentProfile.MainWindowPlacement)
            return;

        _layout.RequestSave(_layout.CurrentProfile with { MainWindowPlacement = placement });
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty || change.Property == WindowStateProperty)
            SchedulePlacementSave();

        if (change.Property == IsVisibleProperty || change.Property == WindowStateProperty)
            _colorSources?.SetWindowVisible(IsVisible && WindowState != WindowState.Minimized);

        // Perf audit P0-2: the shell's decorative infinite animations (Aurora mesh, gradient
        // breathing, presence pulse) gate on this. DataContext is included because it is assigned
        // after construction, and a window that starts hidden in the tray never raises IsVisible.
        if ((change.Property == IsVisibleProperty || change.Property == WindowStateProperty || change.Property == DataContextProperty)
            && DataContext is ViewModels.ShellViewModel shell)
            shell.IsWindowVisible = IsVisible && WindowState != WindowState.Minimized;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        SavePlacement();

        if (App.IsShuttingDown)
        {
            base.OnClosing(e);
            return;
        }

        // Honor the user's chosen close behavior (Settings → General).
        var closeToTray = true;
        if (App.Services?.GetService<DashboardLayoutService>() is { CurrentProfile: { } profile }) // optional service
            closeToTray = profile.CloseToTray;

        if (closeToTray)
        {
            // Keep the app alive in the tray; the window just hides.
            // The user can exit via the tray menu or the in-app Exit button.
            e.Cancel = true;
            Hide();
            base.OnClosing(e);
            return;
        }

        // User wants the X button to fully exit: end the process.
        e.Cancel = true;
        base.OnClosing(e);
        App.RequestApplicationShutdown();
    }

    protected override void OnClosed(EventArgs e)
    {
        _placementSaveTimer?.Stop();
        if (_themeService is not null)
            _themeService.CustomizationApplied -= OnCustomizationApplied;
        base.OnClosed(e);
    }

    private void OnCustomizationApplied(CustomizationSettings settings)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // Every branch also sets TransparencyBackgroundFallback to the opaque palette surface
            // (ThemeService overrides GlassBaseDark with palette.Surface, following the active
            // seed on both a light and a dark palette). That fallback is what actually paints
            // when the requested backdrop is unavailable (Win10, X11 without a compositor) - so
            // it must never be left at whatever translucent value preceded this customization.
            TransparencyBackgroundFallback = OpaqueSurfaceFallbackBrush();

            // Leaving Mica for anything else must clear the DWM backdrop exactly once — not on
            // every apply, since OnCustomizationApplied also fires for unrelated slider nudges
            // while some OTHER material stays selected the whole time (RemEx-rq0xl).
            // "Mica" is recorded only when the Mica branch can actually run - a persisted Mica on a
            // Windows build below 22H2 takes the Acrylic-less fallback path and must not queue a
            // Clear that DWM would reject (review LOW).
            var wasMica = _previousBackgroundMaterial == "Mica";
            var previousMaterial = _previousBackgroundMaterial;
            _previousBackgroundMaterial = settings.BackgroundMaterial == "Mica" && !(OperatingSystem.IsWindows() && MicaBackdrop.IsSupported)
                ? null
                : settings.BackgroundMaterial;
            _micaPending = false;

            // RE-REQUEST THE BACKDROP ONLY WHEN THE EFFECTIVE MODE CHANGED (perf audit P3-68). This
            // handler runs for every apply - every slider settle - and each one assigned a NEW hint
            // array (a changed property to Avalonia, so a fresh transparency request) and, in Mica,
            // repeated both DWM calls. The hint now moves only when the material does, and the DWM
            // call only when Mica is newly selected, the light/dark answer flipped, or an earlier
            // attempt found no handle. The null recorded for unsupported Mica always reads as changed,
            // which is the old behaviour for that path. The rest of each branch (Background, Opacity,
            // the fallback brush) still runs every time: those follow the palette and the sliders.
            var materialChanged = previousMaterial is null
                || !string.Equals(previousMaterial, _previousBackgroundMaterial, StringComparison.Ordinal);
            if (_previousBackgroundMaterial != "Mica")
                _micaAppliedDark = null;

            if (OperatingSystem.IsWindows() && settings.BackgroundMaterial == "Mica" && MicaBackdrop.IsSupported)
            {
                // Deliberately NOT the platform's own Mica transparency hint: Avalonia 12.1.1 never
                // asks DWM for the system backdrop when given that hint — ActualTransparencyLevel
                // reports Mica while DWMWA_SYSTEMBACKDROP_TYPE stays 0 and Avalonia paints its own
                // flat layer instead (docs/REGRESSION-GUARDS.md, "Mica is requested as Transparent
                // + our own DWM call"). Transparent gets a real compositor surface; MicaBackdrop.
                // TryApply below is what actually asks DWM to paint Mica onto it.
                if (materialChanged)
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent, WindowTransparencyLevel.Blur };
                Background = Brushes.Transparent;
                Opacity = 1.0;

                var dark = ActualThemeVariant == ThemeVariant.Dark;
                var micaRequest = MicaBackdrop.Plan(_micaAppliedDark, dark);
                if (micaRequest != MicaBackdrop.Request.None)
                {
                    // A light/dark flip clears first, so DWM sees a real AUTO→MAINWINDOW transition
                    // exactly like Mica→Acrylic→Mica does. Re-requesting MAINWINDOW over itself left
                    // the window without Mica after a Windows dark→light→dark flip (live-check B4).
                    if (micaRequest == MicaBackdrop.Request.Reapply)
                        MicaBackdrop.Clear(this);

                    if (MicaBackdrop.TryApply(this, dark))
                    {
                        _micaAppliedDark = dark;
                    }
                    else
                    {
                        // No handle yet (startup, before Opened) — retried once Opened fires.
                        _micaPending = true;
                    }
                }
            }
            else if (OperatingSystem.IsWindows() && settings.BackgroundMaterial == "Acrylic")
            {
                if (materialChanged)
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur };
                Background = Brushes.Transparent;
                Opacity = 1.0;
                if (wasMica && OperatingSystem.IsWindows()) MicaBackdrop.Clear(this);
            }
            else if (settings.BackgroundMaterial == "Glass")
            {
                // Glass mode: request compositor-level transparency so the desktop is visible
                // behind the window. AppWindowOpacity further controls how much shows through.
                if (materialChanged)
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent, WindowTransparencyLevel.Blur };
                Background = Brushes.Transparent;
                Opacity = Math.Clamp(settings.AppWindowOpacity, 0.1, 1.0);
                if (wasMica && OperatingSystem.IsWindows()) MicaBackdrop.Clear(this);
            }
            else
            {
                // Gradient, Wallpaper, Solid, and all non-transparent modes.
                if (materialChanged)
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.None };
                // Follows the theme's own base (ThemeService overrides GlassBaseDark with
                // palette.Surface) rather than one hardcoded near-black, which was the same
                // window colour on every seed (RemEx-fy0a).
                // OpaqueColor: this branch has just disabled transparency, so the background must
                // actually be opaque. GlassBaseDark carries alpha on some palettes, and the brush
                // form would have made a "non-transparent" window partially transparent.
                Background = OpaqueSurfaceFallbackBrush();
                Opacity = 1.0;
                if (wasMica && OperatingSystem.IsWindows()) MicaBackdrop.Clear(this);
            }
        });
    }

    // Shared by every OnCustomizationApplied branch: an unavailable backdrop must fall back to
    // the opaque palette surface, never a translucent pre-customization value (RemEx-l2yqy).
    // Assigning the fallback in code makes it a LocalValue that outranks the XAML DynamicResource,
    // so it only stays current because ThemeService.ApplyCustomizationCore both writes the
    // GlassBaseDark overrides and raises CustomizationApplied. Move either one and a Win10 / X11
    // window without a compositor keeps painting the previous seed's Surface after a theme switch.
    private static SolidColorBrush OpaqueSurfaceFallbackBrush() =>
        new(ThemeResources.OpaqueColor("GlassBaseDark", Color.FromRgb(0x0A, 0x0A, 0x10)));

    private void OnEscapeExitsFullScreen(object? sender, KeyEventArgs e)
    {
        if (!ShouldExitFullScreenOnEscape(e.Key, WindowState))
            return;

        WindowState = WindowState.Normal;
        e.Handled = true;
    }

    // Pure logic pulled out of OnEscapeExitsFullScreen so it is testable without an Avalonia
    // headless runtime (RemEx-5253o) — this project has none.
    internal static bool ShouldExitFullScreenOnEscape(Key key, WindowState state) =>
        key == Key.Escape && state == WindowState.FullScreen;
}

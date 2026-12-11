using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using System.Reflection;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Controls;
using Remex.Desktop.Services;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// The phone window (RemEx-lycq5, spec §6.1) against the real App resources: one line per state, a close
/// stops the session once, phase 1's toolbar only, and a screen change is checked before a save.
/// </summary>
public sealed class PhoneWindowRenderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remex-phone-window-render-" + Guid.NewGuid().ToString("N"));
    private readonly HostDouble _host = new();
    private readonly FakeHostClipboard _clipboard = new();

    public PhoneWindowRenderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private PhoneWindowPresenter Presenter()
    {
        var viewModel = new PhoneWindowViewModel(() => _host, new PhoneWindowStore(Path.Combine(_dir, "phone_window.json")), TimeProvider.System, _clipboard);
        return new PhoneWindowPresenter(viewModel);
    }

    private static PhoneWindow Open(PhoneWindowPresenter presenter)
    {
        presenter.ShowOrFocus();
        for (var i = 0; i < 100 && presenter.Window is null; i++)
            Dispatcher.UIThread.RunJobs();

        Dispatcher.UIThread.RunJobs();
        presenter.Window.Should().NotBeNull();
        return presenter.Window!;
    }

    private static string Loc(string key) => LocalizationService.Instance[key];

    private static void LineShows(PhoneWindow window, string expected)
    {
        Dispatcher.UIThread.RunJobs();
        var line = window.FindControl<TextBlock>("StateLine")!;
        line.IsEffectivelyVisible.Should().BeTrue();
        line.Text.Should().Be(expected);
        window.FindControl<VideoSurface>("Video")!.IsEffectivelyVisible.Should().BeFalse();
    }

    [AvaloniaFact]
    public void EachStateShowsItsOneLine()
    {
        _host.Phones.Clear();
        var presenter = Presenter();
        var window = Open(presenter);
        window.Owner.Should().BeNull("the phone window must not depend on the main window existing");

        LineShows(window, Loc("PhoneWindow_NoPhone"));

        _host.Phones.Add(HostDouble.Phone);
        presenter.ViewModel.RefreshPhones();
        LineShows(window, Loc("PhoneWindow_Ready"));
        window.FindControl<Button>("ShowMyPhoneButton")!.IsEffectivelyVisible.Should().BeTrue();

        _host.SetPhase(PhoneScreenPhase.WaitingForPhone);
        LineShows(window, Loc("PhoneWindow_Waiting"));

        _host.SetPhase(PhoneScreenPhase.Live);
        Dispatcher.UIThread.RunJobs();
        window.FindControl<TextBlock>("StateLine")!.IsEffectivelyVisible.Should().BeFalse();
        var video = window.FindControl<VideoSurface>("Video")!;
        video.IsEffectivelyVisible.Should().BeTrue();
        Avalonia.Automation.AutomationProperties.GetName(video).Should().Be(Loc("PhoneWindow_LiveName"));

        _host.SetPhase(PhoneScreenPhase.Ended, endReason: "thermal");
        LineShows(window, Loc("PhoneWindow_EndThermal"));
        window.FindControl<Button>("TryAgainButton")!.IsEffectivelyVisible.Should().BeTrue();

        _host.DecoderAvailable = false;
        _host.SetPhase(PhoneScreenPhase.Idle);
        LineShows(window, Loc(PhoneEndReasonText.FfmpegMissingKey));

        window.Close();
    }

    [AvaloniaFact]
    public void ClosingStopsTheSessionOnce()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        _host.SetPhase(PhoneScreenPhase.Live);
        Dispatcher.UIThread.RunJobs();

        window.Close();
        Dispatcher.UIThread.RunJobs();

        _host.Stops.Should().Equal("closed");
        presenter.IsOpen.Should().BeFalse();

        presenter.Close();
        Dispatcher.UIThread.RunJobs();
        _host.Stops.Should().ContainSingle("a closed window has nothing left to stop");
    }

    [AvaloniaFact]
    public void ControlButtonsShowOnlyWhenThePhoneGrantedControl()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        _host.SetPhase(PhoneScreenPhase.Live);
        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.NotRequested);
        Dispatcher.UIThread.RunJobs();

        window.FindControl<Control>("ControlRow")!.IsEffectivelyVisible.Should().BeFalse();
        ControlButtons(window).Should().BeEmpty();

        _host.SetControl(control: true);
        Dispatcher.UIThread.RunJobs();

        window.FindControl<Control>("ControlRow")!.IsEffectivelyVisible.Should().BeTrue();
        ControlButtons(window).Should().BeEquivalentTo(
            "BackButton", "HomeButton", "RecentsButton", "NotificationsButton", "ControlToggle");
        window.FindControl<TextBlock>("ControlLine")!.IsEffectivelyVisible.Should().BeFalse();
        window.FindControl<Control>("Toolbar")!.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or ComboBox && c.IsEffectivelyVisible)
            .Where(c => !c.GetVisualAncestors().OfType<ComboBox>().Any())
            .Select(c => c.Name)
            .Should().BeEquivalentTo(new[] { "PinButton", "QualityBox", "StopButton" }, "control lives in its own row");

        window.Close();
    }

    [AvaloniaFact]
    public void AClickOnThePictureSendsATap()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);

        Click(window, video, PictureFraction(video, 0.25, 0.75));

        var tap = _host.Inputs.Should().ContainSingle().Subject;
        tap.Kind.Should().Be(PhoneScreenInputKinds.Tap);
        tap.X.Should().BeApproximately(0.25f, 0.01f);
        tap.Y.Should().BeApproximately(0.75f, 0.01f);
        video.IsFocused.Should().BeTrue("a click on the picture gives it the keyboard");
        window.Close();
    }

    [AvaloniaFact]
    public void APressInTheBarsSendsNothing()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        window.Width = window.ClientSize.Width * 2;
        Dispatcher.UIThread.RunJobs();
        PhonePictureLayout.TryGetRect(Picture(video), out var x, out _, out _, out var height).Should().BeTrue();
        x.Should().BeGreaterThan(20, "the test is blind unless the picture has bars beside it");

        Click(window, video, new Point(x / 2, height / 2));

        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void AClickOnTheCaptionRowSendsNothing()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        LiveWithControl(presenter, window);
        var titleBar = window.FindControl<Grid>("TitleBar")!;
        var pressReachedTheWindow = false;
        var pressWasHandled = true;
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            pressReachedTheWindow = true;
            pressWasHandled = e.Handled;
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        Click(window, titleBar, new Point(titleBar.Bounds.Width / 2, titleBar.Bounds.Height / 2));

        pressReachedTheWindow.Should().BeTrue();
        pressWasHandled.Should().BeFalse("nothing but the window drag may act on a press in the caption row");
        _host.Inputs.Should().BeEmpty();

        // Typing reaches the phone only through the picture: with the toolbar focused it goes nowhere.
        window.FindControl<ToggleButton>("PinButton")!.Focus(NavigationMethod.Tab).Should().BeTrue();
        window.KeyTextInput("x");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void TheActivatingClickIsSwallowed()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        long now = 1_000_000;
        window.NowMs = () => now;

        RaisePlatform(window, "Activated");
        now += 100;
        Click(window, video, PictureFraction(video, 0.5, 0.5));
        _host.Inputs.Should().BeEmpty("the click that brought the window forward is not meant for the phone");

        now += 150;
        Click(window, video, PictureFraction(video, 0.5, 0.5));
        _host.Inputs.Should().ContainSingle().Which.Kind.Should().Be(PhoneScreenInputKinds.Tap);
        window.Close();
    }

    [AvaloniaFact]
    public void ReleasingAnotherButtonDoesNotEndThePress()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var local = PictureFraction(video, 0.5, 0.5);
        var point = video.TranslatePoint(local, window)!.Value;
        PointerPressedEventArgs? press = null;
        video.AddHandler(InputElement.PointerPressedEvent, (_, e) => press = e, RoutingStrategies.Bubble, handledEventsToo: true);

        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        press.Should().NotBeNull();

        // Avalonia turns a second button into a chord move, so the stray release is raised by hand.
        var properties = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.RightButtonReleased);
        video.RaiseEvent(new PointerReleasedEventArgs(
            video, press!.Pointer, window, point, 0, properties, KeyModifiers.None, MouseButton.Right));
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Should().BeEmpty("the left press is still down");

        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Should().ContainSingle().Which.Kind.Should().Be(PhoneScreenInputKinds.Tap);
        window.Close();
    }

    [AvaloniaFact]
    public void LosingCaptureCancelsTheDrag()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        IPointer? pointer = null;
        video.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Bubble, handledEventsToo: true);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        pointer.Should().NotBeNull();
        pointer!.Captured.Should().BeSameAs(video);
        pointer.Capture(null);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void DeactivatingMidDragCancelsIt()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        RaisePlatform(window, "Deactivated");
        window.MouseMove(start, RawInputModifiers.LeftMouseButton);
        window.MouseUp(start, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void ATabWhilePausedDoesNotStickAfterResuming()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        presenter.ViewModel.IsControlPaused = true;
        Dispatcher.UIThread.RunJobs();
        video.Focus();

        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();
        video.IsFocused.Should().BeFalse("a paused picture lets Tab move focus as usual");
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

        presenter.ViewModel.IsControlOn = true;
        Dispatcher.UIThread.RunJobs();
        video.Focus();
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().ContainSingle().Which.Should().Be(
            new PhoneScreenInput(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Tab));
        window.Close();
    }

    [AvaloniaFact]
    public void TheControlSwitchKeepsFocusOnThePicture()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();
        var toggle = window.FindControl<ToggleButton>("ControlToggle")!;

        Click(window, toggle, new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2));
        presenter.ViewModel.IsControlPaused.Should().BeTrue();
        Click(window, toggle, new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2));
        presenter.ViewModel.IsControlPaused.Should().BeFalse();

        video.IsFocused.Should().BeTrue();
        window.KeyTextInput("a");
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Should().ContainSingle().Which.Text.Should().Be("a");
        window.Close();
    }

    [AvaloniaFact]
    public void ATapAfterARotationWaitsForTheTurnedPicture()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);

        // The phone turned: the meta and the newest frame are landscape, but no landscape frame is painted yet.
        // Headless input renders before it dispatches, so the surface is parked on an empty mailbox to hold that gap.
        video.Mailbox = new FrameMailbox();
        _host.SetMeta(2160, 1080);
        presenter.ViewModel.Frames.Offer(8, 4, 32, new byte[8 * 4 * 4], sequence: 2).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        video.PresentedSize.Should().Be(new PixelSize(4, 8), "the test is blind unless the old picture is still on screen");
        presenter.ViewModel.ControlState.Should().Be(PhoneControlState.Active);

        // Taken after the window followed the new shape, so the point is on the portrait picture still shown.
        Click(window, video, PictureFraction(video, 0.5, 0.5));

        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void TypedTextReachesThePhone()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();

        window.KeyTextInput("hé😀");
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().ContainSingle().Which.Should().Be(new PhoneScreenInput(PhoneScreenInputKinds.Text, Text: "hé😀"));
        window.Close();
    }

    [AvaloniaFact]
    public void TabGoesToThePhoneAndFocusStaysOnThePicture()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();

        window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().ContainSingle().Which.Should().Be(
            new PhoneScreenInput(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Tab, Meta: 1));
        video.IsFocused.Should().BeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void F6MovesFocusToTheToolbar()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();

        window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
        Dispatcher.UIThread.RunJobs();

        video.IsFocused.Should().BeFalse();
        window.FindControl<ToggleButton>("PinButton")!.IsFocused.Should().BeTrue();
        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void F6IsLeftAloneWhenTheToolbarCannotTakeFocus()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        window.FindControl<ToggleButton>("PinButton")!.IsEnabled = false;
        video.Focus();
        bool? handled = null;
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => handled = e.Handled, RoutingStrategies.Bubble, handledEventsToo: true);

        window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
        Dispatcher.UIThread.RunJobs();

        handled.Should().BeFalse("a key that did nothing must stay free for the rest of the window");
        video.IsFocused.Should().BeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void TheBackButtonKeepsFocusOnThePicture()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();
        var back = window.FindControl<Button>("BackButton")!;

        Click(window, back, new Point(back.Bounds.Width / 2, back.Bounds.Height / 2));

        _host.Inputs.Should().ContainSingle().Which.Should().Be(
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Back));
        video.IsFocused.Should().BeTrue("typing must carry on into the phone after Back");
        window.Close();
    }

    [AvaloniaFact]
    public void TheSurfaceOffersAnInputMethodClient()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();

        var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        video.RaiseEvent(request);

        request.Client.Should().NotBeNull("Win32 turns the IME off for a focused control that offers no client");
        request.Client!.TextViewVisual.Should().BeSameAs(video);
        request.Client.SupportsPreedit.Should().BeFalse();
        window.Close();
    }

    [AvaloniaFact]
    public void ViewOnlyShowsTheReasonLine()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);

        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);
        Dispatcher.UIThread.RunJobs();

        var line = window.FindControl<TextBlock>("ControlLine")!;
        line.IsEffectivelyVisible.Should().BeTrue();
        line.Text.Should().Be(Loc("PhoneWindow_ControlNotEnabled"));
        ControlButtons(window).Should().BeEmpty();

        Click(window, video, PictureFraction(video, 0.5, 0.5));
        _host.Inputs.Should().BeEmpty();

        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.AppScope);
        Dispatcher.UIThread.RunJobs();
        line.Text.Should().Be(Loc("PhoneWindow_ControlSingleApp"));
        window.Close();
    }

    [AvaloniaFact]
    public void PausedClicksSendNothing()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var toggle = window.FindControl<ToggleButton>("ControlToggle")!;
        toggle.IsChecked.Should().BeTrue();

        Click(window, toggle, new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2));

        toggle.IsChecked.Should().BeFalse();
        presenter.ViewModel.IsControlPaused.Should().BeTrue();
        window.FindControl<TextBlock>("ControlLine")!.Text.Should().Be(Loc("PhoneWindow_ControlPaused"));
        Click(window, video, PictureFraction(video, 0.5, 0.5));
        video.Focus();
        window.KeyTextInput("x");
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void TheControlRowDoesNotLetterboxThePicture()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        _host.SetPhase(PhoneScreenPhase.Live);
        OfferFrame(presenter);
        var body = window.FindControl<Grid>("Body")!;
        (body.Bounds.Width / body.Bounds.Height).Should().BeApproximately(presenter.ViewModel.AspectRatio, 0.01);

        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        window.FindControl<Control>("ControlRow")!.IsEffectivelyVisible.Should().BeTrue();
        (body.Bounds.Width / body.Bounds.Height).Should().BeApproximately(presenter.ViewModel.AspectRatio, 0.01,
            "the window grows by the row instead of shrinking the picture");
        window.Close();
    }

    [AvaloniaFact]
    public void PinningKeepsTheWindowOnTop()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        window.Topmost.Should().BeFalse();

        presenter.ViewModel.IsPinned = true;
        Dispatcher.UIThread.RunJobs();

        window.Topmost.Should().BeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void AScreenChangeRevalidatesBeforeSaving()
    {
        var primary = new PixelRect(0, 0, 1920, 1040);
        var second = new PixelRect(1920, 0, 1920, 1040);
        var presenter = Presenter();
        var window = Open(presenter);
        window.ReadScreens = () => new PhoneWindow.ScreenLayout([primary, second], primary, 1.0);

        window.Position = new PixelPoint(2500, 100);
        window.Position.X.Should().Be(2500, "the test is blind unless the window really sits on the second monitor");
        window.ScheduleSave();

        // The second monitor is unplugged before the debounced save fires.
        window.ReadScreens = () => new PhoneWindow.ScreenLayout([primary], primary, 1.0);
        window.HandleScreensChanged();
        window.FlushPendingSave();

        var saved = presenter.ViewModel.SavedBounds;
        saved.Should().NotBeNull();
        saved!.X.Should().BeLessThan(primary.Right - PhoneWindowPlacement.MinVisible,
            "a position on a screen that is gone must never be saved");
        window.Position.X.Should().BeLessThan(primary.Right);
        window.Close();
    }

    [AvaloniaFact]
    public void ShowOrFocusKeepsOneWindow()
    {
        var presenter = Presenter();
        var first = Open(presenter);

        presenter.ShowOrFocus();
        Dispatcher.UIThread.RunJobs();

        presenter.Window.Should().BeSameAs(first);
        presenter.Close();
        Dispatcher.UIThread.RunJobs();
        presenter.IsOpen.Should().BeFalse();
    }

    // Seen on Connor's PC (2026-12-10): after the window had been closed once, every later session was black.
    // The closed window's surface still listened to the shared mailbox and took each frame first.
    [AvaloniaFact]
    public void AWindowOpenedAfterACloseStillShowsThePicture()
    {
        var presenter = Presenter();
        var first = Open(presenter);
        _host.SetPhase(PhoneScreenPhase.Live);
        OfferFrame(presenter);
        first.FindControl<VideoSurface>("Video")!.PresentedSize.Should().NotBeNull();

        presenter.Close();
        Dispatcher.UIThread.RunJobs();
        presenter.IsOpen.Should().BeFalse();

        var second = Open(presenter);
        second.Should().NotBeSameAs(first);
        _host.SetPhase(PhoneScreenPhase.Live);
        for (var i = 0; i < 3; i++)
            OfferFrame(presenter);

        second.FindControl<VideoSurface>("Video")!.PresentedSize.Should().Be(new PixelSize(4, 8));
        presenter.Close();
        Dispatcher.UIThread.RunJobs();
    }

    // Seen on Connor's PC (2026-12-10): the window could not be moved. ChromeHost's background sat over the
    // decorations' drag region and the caption row above it was not hit-testable.
    [AvaloniaFact]
    public void TheCaptionRowDragsTheWindow()
    {
        var window = Open(Presenter());

        var titleBar = window.FindControl<Grid>("TitleBar")!;
        titleBar.IsHitTestVisible.Should().BeTrue();
        titleBar.Background.Should().NotBeNull("a panel with no background is not hit");
        titleBar.GetValue(WindowDecorationProperties.ElementRoleProperty).ToString().Should().Be("TitleBar");

        window.Close();
    }

    private static IEnumerable<string?> ControlButtons(PhoneWindow window) =>
        window.FindControl<Control>("ControlRow")!.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton && c.IsEffectivelyVisible)
            .Select(c => c.Name);

    /// <summary>Live, control and typing granted, one frame of the meta's shape painted, past the activation guard.</summary>
    private VideoSurface LiveWithControl(PhoneWindowPresenter presenter, PhoneWindow window)
    {
        // Past the 200 ms that follow Activated, whenever the headless window was activated.
        window.NowMs = () => Environment.TickCount64 + 10_000;
        _host.SetPhase(PhoneScreenPhase.Live);
        _host.SetControl(control: true);
        OfferFrame(presenter);
        var video = window.FindControl<VideoSurface>("Video")!;
        video.PresentedSize.Should().NotBeNull();
        _host.Inputs.Clear();
        return video;
    }

    // The platform's own activation callbacks (what Win32 raises); the interface hides them, so reflection finds them.
    private static void RaisePlatform(PhoneWindow window, string callback)
    {
        var impl = window.PlatformImpl!;
        var property = impl.GetType()
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(p => p.Name == callback || p.Name.EndsWith("." + callback, StringComparison.Ordinal));
        ((Action)property.GetValue(impl)!).Invoke();
        Dispatcher.UIThread.RunJobs();
    }

    private static PhonePicture Picture(VideoSurface video) =>
        new(video.Bounds.Width, video.Bounds.Height, video.PresentedSize!.Value.Width, video.PresentedSize.Value.Height);

    private static Point PictureFraction(VideoSurface video, double fx, double fy)
    {
        PhonePictureLayout.TryGetRect(Picture(video), out var x, out var y, out var width, out var height).Should().BeTrue();
        return new Point(x + (fx * width), y + (fy * height));
    }

    private static void Click(PhoneWindow window, Visual target, Point local)
    {
        var point = target.TranslatePoint(local, window)!.Value;
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void OfferFrame(PhoneWindowPresenter presenter)
    {
        presenter.ViewModel.Frames.Offer(4, 8, 16, new byte[4 * 8 * 4], sequence: 1).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class HostDouble : IPhoneScreenService
    {
        public static readonly PhoneScreenPhone Phone = new("phone-a", "Pixel A");

        public List<PhoneScreenPhone> Phones { get; } = [Phone];

        public List<string> Stops { get; } = [];

        public bool DecoderAvailable { get; set; } = true;

        public PhoneScreenSessionState State { get; private set; } =
            new(PhoneScreenPhase.Idle, null, null, null, null, 0, 0, 0, "screen", true);

        public event EventHandler<PhoneScreenSessionState>? StateChanged;

        public event EventHandler<PhoneScreenFrame>? FrameReady { add { } remove { } }

        public event EventHandler<PhoneScreenOffer>? OfferReceived { add { } remove { } }

        public IReadOnlyList<PhoneScreenPhone> AvailablePhones() => Phones.ToList();

        public Task RequestAsync(string clientId, PhoneScreenPreset preset, string? inReplyToOfferId, CancellationToken cancellationToken)
        {
            SetPhase(PhoneScreenPhase.Requesting);
            return Task.CompletedTask;
        }

        public Task StopAsync(string reason)
        {
            Stops.Add(reason);
            SetPhase(PhoneScreenPhase.Ended, endReason: reason);
            return Task.CompletedTask;
        }

        public void Tune(int fps, int bitrateKbps)
        {
        }

        public void RequestKeyframe()
        {
        }

        public List<PhoneScreenInput> Inputs { get; } = [];

        public PhoneScreenInputResult SendInput(PhoneScreenInput input)
        {
            Inputs.Add(input);
            return PhoneScreenInputResult.Queued;
        }

        // 1080x2160 has the shape of the 4x8 test frames, so a picture on screen agrees with the meta.
        public void SetPhase(PhoneScreenPhase phase, string? endReason = null)
        {
            State = new PhoneScreenSessionState(phase, Phone.ClientId, Phone.DisplayName, "s-1", endReason, 1080, 2160, 0, "screen", DecoderAvailable);
            StateChanged?.Invoke(this, State);
        }

        public void SetMeta(int width, int height)
        {
            State = State with { Width = width, Height = height };
            StateChanged?.Invoke(this, State);
        }

        public void SetControl(bool control, string? blockedReason = null)
        {
            State = State with { ControlAvailable = control, TypingAvailable = control, ControlBlockedReason = control ? null : blockedReason };
            StateChanged?.Invoke(this, State);
        }
    }
}

using Avalonia;
using Avalonia.Controls;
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
        ControlButtons(window).Should().BeEquivalentTo("NotificationsButton", "ControlToggle");
        window.FindControl<TextBlock>("ControlLine")!.IsEffectivelyVisible.Should().BeFalse();
        window.FindControl<Control>("Toolbar")!.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or ComboBox && c.IsEffectivelyVisible)
            .Where(c => !c.GetVisualAncestors().OfType<ComboBox>().Any())
            .Select(c => c.Name)
            .Should().BeEquivalentTo(new[] { "PinButton", "MouseButtonsButton", "QualityBox", "StopButton" }, "control lives in its own row");

        window.Close();
    }

    [AvaloniaFact]
    public void TheNavigationRowSitsBelowThePictureInSamsungOrder()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        _host.SetPhase(PhoneScreenPhase.Live);
        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);
        Dispatcher.UIThread.RunJobs();

        var screen = window.FindControl<Border>("Screen")!;
        var buttons = new[] { "RecentsButton", "HomeButton", "BackButton" }.Select(n => window.FindControl<Button>(n)!).ToList();
        var lefts = buttons.Select(b => b.TranslatePoint(default, window)!.Value.X).ToList();
        lefts.Should().BeInAscendingOrder("Recents, Home, Back from left to right");
        foreach (var button in buttons)
        {
            button.IsEffectivelyVisible.Should().BeTrue();
            button.TranslatePoint(default, window)!.Value.Y.Should().BeGreaterThan(screen.TranslatePoint(new Point(0, screen.Bounds.Height), window)!.Value.Y - 0.5);
            button.IsEffectivelyEnabled.Should().BeFalse("control is unavailable");
            button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Should().ContainSingle("drawn, never a text glyph");
        }

        Avalonia.Automation.AutomationProperties.GetName(buttons[0]).Should().Be(Loc("PhoneWindow_Recents"));
        ToolTip.GetTip(buttons[2]).Should().Be(Loc("PhoneWindow_Back"));

        _host.SetControl(control: true);
        Dispatcher.UIThread.RunJobs();
        buttons.Should().OnlyContain(b => b.IsEffectivelyEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void TheBezelAndCaptionRowMoveTheWindowButThePictureDoesNot()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var moves = 0;
        window.BeginMove = _ => moves++;
        _host.SetPhase(PhoneScreenPhase.Live);
        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);
        OfferFrame(presenter);

        var titleBar = window.FindControl<Grid>("TitleBar")!;
        Click(window, titleBar, new Point(20, titleBar.Bounds.Height / 2));
        moves.Should().Be(1);

        var body = window.FindControl<Border>("PhoneBody")!;
        Click(window, body, new Point(body.Bounds.Width / 2, body.Bounds.Height - 3));
        moves.Should().Be(2, "the bezel under the chin moves the window");

        var video = window.FindControl<VideoSurface>("Video")!;
        Click(window, video, PictureFraction(video, 0.5, 0.5));
        moves.Should().Be(2, "a press on the picture is never a window drag, even without control");
        window.Close();
    }

    [AvaloniaFact]
    public void TheGripsResizeFromTheirEdge()
    {
        var window = Open(Presenter());
        var edges = new List<WindowEdge>();
        window.BeginResize = (edge, _) => edges.Add(edge);

        Click(window, window, new Point(window.ClientSize.Width - 2, window.ClientSize.Height / 2));
        Click(window, window, new Point(2, 2));

        edges.Should().Equal(WindowEdge.East, WindowEdge.NorthWest);
        window.Close();
    }

    [AvaloniaFact]
    public void WithoutTransparencyTheWindowIsOpaque()
    {
        var window = Open(Presenter());
        window.WindowDecorations.Should().Be(WindowDecorations.None, "the body is the frame");
        window.TransparencyLevelHint.Should().Equal(WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None);

        window.ApplyBackgroundFor(WindowTransparencyLevel.None);
        var brush = window.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Subject;
        brush.Color.A.Should().Be(255, "nothing behind the phone body shows through as black or garbage");
        var surface = ThemeResources.OpaqueColor("GlassBaseDark", default);
        brush.Color.Should().Be(surface, "the palette's surface, not a literal");

        window.ApplyBackgroundFor(WindowTransparencyLevel.Transparent);
        window.Background.Should().Be(Avalonia.Media.Brushes.Transparent);
        window.Close();
    }

    [AvaloniaFact]
    public void ScreenOnlyHidesTheChromeAndKeepsThePictureInShape()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var body = window.FindControl<Grid>("Body")!;
        var phoneBody = window.FindControl<Border>("PhoneBody")!;

        var screenOnly = window.FindControl<Button>("ScreenOnlyButton")!;
        Click(window, screenOnly, new Point(screenOnly.Bounds.Width / 2, screenOnly.Bounds.Height / 2));
        Dispatcher.UIThread.RunJobs();

        window.FindControl<Control>("ChromeHost")!.IsEffectivelyVisible.Should().BeFalse();
        window.FindControl<Control>("NavRow")!.IsEffectivelyVisible.Should().BeFalse();
        (body.Bounds.Width / body.Bounds.Height).Should().BeApproximately(presenter.ViewModel.AspectRatio, 0.01,
            "the window shrinks by the hidden chrome instead of letterboxing the picture");

        var restore = window.FindControl<Button>("ShowControlsButton")!;
        restore.IsEffectivelyVisible.Should().BeTrue();
        var restoreBounds = new Rect(restore.TranslatePoint(default, window)!.Value, restore.Bounds.Size);
        var phoneBounds = new Rect(phoneBody.TranslatePoint(default, window)!.Value, phoneBody.Bounds.Size);
        restoreBounds.Intersects(phoneBounds).Should().BeFalse($"it sits just outside the phone body ({restoreBounds} vs {phoneBounds})");
        restoreBounds.X.Should().BeGreaterThan(phoneBounds.Center.X);
        restoreBounds.Bottom.Should().BeLessThanOrEqualTo(phoneBounds.Y + 0.5);

        // Still movable by the bezel, and the picture still takes the clicks.
        var moves = 0;
        window.BeginMove = _ => moves++;
        Click(window, phoneBody, new Point(3, phoneBody.Bounds.Height / 2));
        moves.Should().Be(1);
        Click(window, video, PictureFraction(video, 0.5, 0.5));
        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Up);

        Click(window, restore, new Point(restore.Bounds.Width / 2, restore.Bounds.Height / 2));
        Dispatcher.UIThread.RunJobs();
        window.FindControl<Control>("ChromeHost")!.IsEffectivelyVisible.Should().BeTrue();
        window.FindControl<Control>("NavRow")!.IsEffectivelyVisible.Should().BeTrue();
        (body.Bounds.Width / body.Bounds.Height).Should().BeApproximately(presenter.ViewModel.AspectRatio, 0.01);
        window.Close();
    }

    [AvaloniaFact]
    public void AltF4ClosesTheWindowInScreenOnlyMode()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        presenter.ViewModel.IsScreenOnly = true;
        Dispatcher.UIThread.RunJobs();
        video.Focus();

        window.KeyPress(Key.F4, RawInputModifiers.Alt, PhysicalKey.F4, null);
        Dispatcher.UIThread.RunJobs();

        presenter.IsOpen.Should().BeFalse();
        _host.Stops.Should().Equal("closed");
        _host.Inputs.Should().BeEmpty();
    }

    [AvaloniaFact]
    public void MouseButtonsFollowTheirDefaults()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);

        Click(window, video, PictureFraction(video, 0.25, 0.75), MouseButton.Right);
        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.Middle);
        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.XButton1);
        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.XButton2);

        _host.Inputs.Should().HaveCount(4);
        var longPress = _host.Inputs[0];
        longPress.Kind.Should().Be(PhoneScreenInputKinds.LongPress, "right click is a long press where it was clicked");
        longPress.X.Should().BeApproximately(0.25f, 0.01f);
        longPress.Y.Should().BeApproximately(0.75f, 0.01f);
        longPress.DurationMs.Should().BeNull("the phone's 600 ms default applies");
        _host.Inputs.Skip(1).Select(i => (i.Kind, i.KeyName)).Should().Equal(
            (PhoneScreenInputKinds.Global, PhoneScreenGlobalKeys.Home),
            (PhoneScreenInputKinds.Global, PhoneScreenGlobalKeys.Back),
            (PhoneScreenInputKinds.Global, PhoneScreenGlobalKeys.Recents));
        window.Close();
    }

    [AvaloniaFact]
    public void ARemappedButtonDoesWhatItWasSetTo()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        presenter.ViewModel.RightButtonActionIndex = (int)PhoneMouseAction.Search;
        presenter.ViewModel.MiddleButtonActionIndex = (int)PhoneMouseAction.Nothing;

        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.Right);
        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.Middle);

        _host.Inputs.Should().ContainSingle().Which.Should().Be(
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.AllApps));

        presenter.ViewModel.ResetMouseButtonsCommand.Execute(null);
        _host.Inputs.Clear();
        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.Middle);
        _host.Inputs.Should().ContainSingle().Which.KeyName.Should().Be(PhoneScreenGlobalKeys.Home);

        // A global from a mouse button still needs control.
        presenter.ViewModel.IsControlPaused = true;
        _host.Inputs.Clear();
        Click(window, video, PictureFraction(video, 0.5, 0.5), MouseButton.XButton1);
        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void CtrlFOpensThePhoneSearch()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();

        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().ContainSingle().Which.Should().Be(
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.AllApps));
        window.Close();
    }

    // X11 reports an edge drag as Unspecified; without the Win32 hook nothing else would ever fit the window.
    [AvaloniaFact]
    public void WithoutTheWin32HookAResizeIsFittedOnceItSettles()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        window.FitsAfterSettle = true;
        _host.SetPhase(PhoneScreenPhase.Live);
        OfferFrame(presenter);
        var body = window.FindControl<Grid>("Body")!;
        var dragged = new Size(window.ClientSize.Width + 60, window.ClientSize.Height - 40);

        PlatformResize(window, dragged, WindowResizeReason.Unspecified);

        window.ClientSize.Should().Be(dragged, "nothing fights the pointer while it moves");
        window.SettlePending.Should().BeTrue();

        window.SettleNow();
        Dispatcher.UIThread.RunJobs();

        window.SettlePending.Should().BeFalse("our own fit does not count as another drag");
        (body.Bounds.Width / body.Bounds.Height).Should().BeApproximately(presenter.ViewModel.AspectRatio, 0.01);

        // A window manager that answers the fit with the dragged size again is not asked a second time.
        var fitted = window.ClientSize;
        PlatformResize(window, dragged, WindowResizeReason.Unspecified);
        window.SettleNow();
        Dispatcher.UIThread.RunJobs();
        window.ClientSize.Should().Be(dragged);
        window.SettlePending.Should().BeFalse();
        fitted.Should().NotBe(dragged, "the test is blind unless the fit changed something");
        window.Close();
    }

    [AvaloniaFact]
    public void AFitAskedForDuringADragWaitsForTheDragToEnd()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        _host.SetPhase(PhoneScreenPhase.Live);
        OfferFrame(presenter);
        var body = window.FindControl<Grid>("Body")!;
        var before = window.ClientSize;
        var handled = false;

        window.OnWndProc(0, 0x0231, 0, 0, ref handled); // WM_ENTERSIZEMOVE
        _host.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        window.FindControl<Control>("ControlRow")!.IsEffectivelyVisible.Should().BeTrue();
        window.ClientSize.Should().Be(before, "the control row's fit waits for the pointer to let go");

        window.OnWndProc(0, 0x0232, 0, 0, ref handled); // WM_EXITSIZEMOVE
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        window.ClientSize.Should().NotBe(before);
        (body.Bounds.Width / body.Bounds.Height).Should().BeApproximately(presenter.ViewModel.AspectRatio, 0.01);
        handled.Should().BeFalse("the hook never swallows a message");
        window.Close();
    }

    // Screen-only hides the toolbar and Tab belongs to the phone, so F6 is the only keyboard way back out.
    [AvaloniaFact]
    public void F6InScreenOnlyReachesTheRestoreButton()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        presenter.ViewModel.IsScreenOnly = true;
        Dispatcher.UIThread.RunJobs();
        video.Focus();

        window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
        Dispatcher.UIThread.RunJobs();

        var restore = window.FindControl<Button>("ShowControlsButton")!;
        restore.IsFocused.Should().BeTrue();
        window.FindControl<Panel>("RestoreHost")!.Opacity.Should().Be(1, "a focused control is never faded out");
        _host.Inputs.Should().BeEmpty();

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();

        presenter.ViewModel.IsScreenOnly.Should().BeFalse();
        video.IsFocused.Should().BeTrue("focus goes back to the picture, not nowhere");
        window.Close();
    }

    [AvaloniaFact]
    public void InScreenOnlyTheGripsHugTheBodyNotTheWindow()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        presenter.ViewModel.IsScreenOnly = true;
        Dispatcher.UIThread.RunJobs();
        var edges = new List<WindowEdge>();
        window.BeginResize = (edge, _) => edges.Add(edge);
        window.BeginMove = _ => { };
        var body = window.FindControl<Border>("PhoneBody")!;
        var bodyTopRight = body.TranslatePoint(new Point(body.Bounds.Width, 0), window)!.Value;

        Click(window, window, new Point(window.ClientSize.Width / 3, bodyTopRight.Y - 2));
        Click(window, window, new Point(bodyTopRight.X + 2, window.ClientSize.Height / 2));

        edges.Should().Equal(WindowEdge.North, WindowEdge.East);
        window.Close();
    }

    // RemEx-lycq5.17: "Tab doesn't do anything". The PC does send it; what it must never do is walk focus out of
    // the picture when one Tab is refused, or every key after it lands on the toolbar.
    [AvaloniaFact]
    public void TabStaysOnThePictureWhenThePhoneRefusesIt()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        video.Focus();
        _host.InputResult = PhoneScreenInputResult.Throttled;

        window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();

        video.IsFocused.Should().BeTrue();
        _host.InputResult = PhoneScreenInputResult.Queued;
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Last().Should().Be(new PhoneScreenInput(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Tab, Meta: 0));
        video.IsFocused.Should().BeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void AClickOnThePictureIsATouchDownThenUp()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);

        Click(window, video, PictureFraction(video, 0.25, 0.75));

        _host.Inputs.Select(i => (i.Kind, i.Phase)).Should().Equal(
            (PhoneScreenInputKinds.Touch, PhoneScreenTouchPhases.Down), (PhoneScreenInputKinds.Touch, PhoneScreenTouchPhases.Up));
        foreach (var touch in _host.Inputs)
        {
            touch.X.Should().BeApproximately(0.25f, 0.01f);
            touch.Y.Should().BeApproximately(0.75f, 0.01f);
        }

        video.IsFocused.Should().BeTrue("a click on the picture gives it the keyboard");
        window.Close();
    }

    /// <summary>A clock the test moves by hand, far past the window's activation guard.</summary>
    private static Action<long> HandClock(PhoneWindow window)
    {
        var now = Environment.TickCount64 + 1_000_000;
        window.NowMs = () => now;
        return ms => now += ms;
    }

    [AvaloniaFact]
    public void ThePhoneFollowsADragWhileTheButtonIsHeld()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var advance = HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var middle = video.TranslatePoint(PictureFraction(video, 0.5, 0.5), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        _host.Inputs.Should().ContainSingle().Which.Phase.Should().Be(PhoneScreenTouchPhases.Down, "the finger goes down at once");

        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(middle, RawInputModifiers.LeftMouseButton);
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        _host.Inputs.Select(i => i.Phase).Should().Equal(
            [PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Move, PhoneScreenTouchPhases.Move], "moves go before the release");
        _host.Inputs[1].Y.Should().BeApproximately(0.5f, 0.01f);
        _host.Inputs[2].Y.Should().BeApproximately(0.8f, 0.01f);

        // Off the window's edge: still captured, clamped to the picture.
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(new Point(end.X, window.ClientSize.Height + 200), RawInputModifiers.LeftMouseButton);
        _host.Inputs[^1].Y.Should().Be(1f);

        window.MouseUp(new Point(end.X, window.ClientSize.Height + 200), MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        _host.Inputs[^1].Phase.Should().Be(PhoneScreenTouchPhases.Up);
        _host.Inputs[^1].Y.Should().Be(1f);
        _host.Inputs.Should().OnlyContain(i => i.Kind == PhoneScreenInputKinds.Touch, "no tap or swipe is sent for the left button");
        window.Close();
    }

    [AvaloniaFact]
    public void ARefusedDownSendsNothingMoreForThatPress()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var advance = HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        _host.InputResult = PhoneScreenInputResult.Throttled;
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        _host.InputResult = PhoneScreenInputResult.Queued;
        advance(1000);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        RaisePlatform(window, "Deactivated");
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public void PausingControlMidDragLiftsTheFinger()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        presenter.ViewModel.IsControlPaused = true;
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Select(i => i.Phase).Should().Equal([PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel], "at once, not at the release");
        window.MouseUp(start, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel);
        window.Close();
    }

    [AvaloniaFact]
    public void ClosingMidDragLiftsTheFinger()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        HandClock(window);

        window.MouseDown(video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value, MouseButton.Left, RawInputModifiers.None);
        window.Close();
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel);
        _host.Stops.Should().Equal("closed");
    }

    [AvaloniaFact]
    public void HidingThePictureMidDragLiftsTheFinger()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        // The phone shown is streaming this PC: the window swaps the picture for the mirror notice.
        presenter.ViewModel.OnDesktopViewersChanged(
            [new DesktopViewer(HostDouble.Phone.ClientId, HostDouble.Phone.DisplayName, Remex.Core.Models.DesktopCaptureMode.VirtualDesktop, [])]);
        Dispatcher.UIThread.RunJobs();
        presenter.ViewModel.ShowVideo.Should().BeFalse("the test is blind unless the picture went away");
        _host.Inputs.Select(i => i.Phase).Should().Equal([PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel], "at once, not at the release");
        window.MouseUp(start, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel);
        window.Close();
    }

    [AvaloniaFact]
    public void AnUpRefusedAfterARotationIsSentAsACancel()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);

        // Turned mid-press, landscape meta and frame, the portrait picture still painted (as in the tap test above).
        video.Mailbox = new FrameMailbox();
        _host.SetMeta(2160, 1080);
        presenter.ViewModel.Frames.Offer(8, 4, 32, new byte[8 * 4 * 4], sequence: 2).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        video.PresentedSize.Should().Be(new PixelSize(4, 8), "the test is blind unless the old picture is still on screen");
        presenter.ViewModel.ControlState.Should().Be(PhoneControlState.Active);

        window.MouseUp(start, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel);
        window.Close();
    }

    [AvaloniaFact]
    public void AMoveTheServiceRefusedIsSentAgainFromTheSamePoint()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var advance = HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        _host.InputResult = PhoneScreenInputResult.Throttled;
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        _host.InputResult = PhoneScreenInputResult.Queued;

        // The pointer has not moved since, but the phone never heard of that point.
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);

        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Move);
        _host.Inputs[^1].Y.Should().BeApproximately(0.8f, 0.01f);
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
        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Up);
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
        _host.Inputs.Select(i => i.Phase).Should().Equal([PhoneScreenTouchPhases.Down], "the left press is still down");

        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        _host.Inputs.Select(i => i.Phase).Should().Equal(PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Up);
        window.Close();
    }

    [AvaloniaFact]
    public void LosingCaptureCancelsTheDrag()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var advance = HandClock(window);
        IPointer? pointer = null;
        video.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Bubble, handledEventsToo: true);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        pointer.Should().NotBeNull();
        pointer!.Captured.Should().BeSameAs(video);
        pointer.Capture(null);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Select(i => i.Phase).Should().Equal(
            PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Move, PhoneScreenTouchPhases.Cancel);
        _host.Inputs[^1].Y.Should().BeApproximately(0.8f, 0.01f);
        window.Close();
    }

    [AvaloniaFact]
    public void DeactivatingMidDragCancelsIt()
    {
        var presenter = Presenter();
        var window = Open(presenter);
        var video = LiveWithControl(presenter, window);
        var advance = HandClock(window);
        var start = video.TranslatePoint(PictureFraction(video, 0.5, 0.3), window)!.Value;
        var end = video.TranslatePoint(PictureFraction(video, 0.5, 0.8), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        RaisePlatform(window, "Deactivated");
        advance(PhonePointerMapper.TouchMoveIntervalMs);
        window.MouseMove(start, RawInputModifiers.LeftMouseButton);
        window.MouseUp(start, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        _host.Inputs.Select(i => i.Phase).Should().Equal(
            PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Move, PhoneScreenTouchPhases.Cancel);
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

    // A resize as the platform reports it, reason included; the interface hides Resize, the headless impl does not.
    private static void PlatformResize(PhoneWindow window, Size clientSize, WindowResizeReason reason)
    {
        var impl = window.PlatformImpl!;
        impl.GetType().GetMethod("Resize", [typeof(Size), typeof(WindowResizeReason)])!.Invoke(impl, [clientSize, reason]);
        Dispatcher.UIThread.RunJobs();
    }

    private static PhonePicture Picture(VideoSurface video) =>
        new(video.Bounds.Width, video.Bounds.Height, video.PresentedSize!.Value.Width, video.PresentedSize.Value.Height);

    private static Point PictureFraction(VideoSurface video, double fx, double fy)
    {
        PhonePictureLayout.TryGetRect(Picture(video), out var x, out var y, out var width, out var height).Should().BeTrue();
        return new Point(x + (fx * width), y + (fy * height));
    }

    private static void Click(PhoneWindow window, Visual target, Point local, MouseButton button = MouseButton.Left)
    {
        var point = target.TranslatePoint(local, window)!.Value;
        window.MouseDown(point, button, RawInputModifiers.None);
        window.MouseUp(point, button, RawInputModifiers.None);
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

        /// <summary>What the gate answers; anything but Queued records nothing.</summary>
        public PhoneScreenInputResult InputResult { get; set; } = PhoneScreenInputResult.Queued;

        public PhoneScreenInputResult SendInput(PhoneScreenInput input)
        {
            // As the real service: once stopped, nothing more is sent.
            if (State.Phase != PhoneScreenPhase.Live)
                return PhoneScreenInputResult.NotLive;

            if (InputResult == PhoneScreenInputResult.Queued)
                Inputs.Add(input);

            return InputResult;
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

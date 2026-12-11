using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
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

    public PhoneWindowRenderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private PhoneWindowPresenter Presenter()
    {
        var viewModel = new PhoneWindowViewModel(() => _host, new PhoneWindowStore(Path.Combine(_dir, "phone_window.json")), TimeProvider.System);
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
    public void TheToolbarHasNoPhaseTwoButtons()
    {
        var window = Open(Presenter());
        _host.SetPhase(PhoneScreenPhase.Live);
        Dispatcher.UIThread.RunJobs();

        var toolbar = window.FindControl<Control>("Toolbar")!;
        toolbar.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or ComboBox && c.IsEffectivelyVisible)
            .Where(c => !c.GetVisualAncestors().OfType<ComboBox>().Any())
            .Select(c => c.Name)
            .Should().BeEquivalentTo(new[] { "PinButton", "QualityBox", "StopButton" },
                "phase 1 is view only: no Back, Home, Recents or screenshot");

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

        public void SetPhase(PhoneScreenPhase phase, string? endReason = null)
        {
            State = new PhoneScreenSessionState(phase, Phone.ClientId, Phone.DisplayName, "s-1", endReason, 1080, 2400, 0, "screen", DecoderAvailable);
            StateChanged?.Invoke(this, State);
        }
    }
}

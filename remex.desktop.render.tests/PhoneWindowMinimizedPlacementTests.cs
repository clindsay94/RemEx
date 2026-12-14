using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// Windows parks a minimized window at (-32000, -32000). That is not a place the person put it, so it must not be
/// judged off-screen, moved, or saved over the real spot (RemEx-ctcxv.11).
/// </summary>
public sealed class PhoneWindowMinimizedPlacementTests : IDisposable
{
    private static readonly PixelRect Primary = new(0, 0, 1920, 1040);
    private static readonly PixelPoint Parked = new(-32000, -32000);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remex-phone-window-minimized-" + Guid.NewGuid().ToString("N"));

    public PhoneWindowMinimizedPlacementTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private (PhoneWindowPresenter Presenter, PhoneWindow Window) OpenPlaced()
    {
        var viewModel = new PhoneWindowViewModel(() => new HostDouble(), new PhoneWindowStore(Path.Combine(_dir, "phone_window.json")), TimeProvider.System, new FakeHostClipboard());
        var presenter = new PhoneWindowPresenter(viewModel);
        presenter.ShowOrFocus();
        for (var i = 0; i < 100 && presenter.Window is null; i++)
            Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        var window = presenter.Window!;
        window.ReadScreens = () => new PhoneWindow.ScreenLayout([Primary], Primary, 1.0);
        window.Position = new PixelPoint(300, 100);
        window.ScheduleSave();
        window.FlushPendingSave();
        presenter.ViewModel.SavedBounds!.X.Should().Be(300, "the test is blind unless a real spot was saved first");
        return (presenter, window);
    }

    [AvaloniaFact]
    public void WhileMinimized_TheWindowIsNotMovedAndItsSavedSpotIsKept()
    {
        var (presenter, window) = OpenPlaced();
        var saved = presenter.ViewModel.SavedBounds;

        window.WindowState = WindowState.Minimized;
        window.Position = Parked;
        window.HandleScreensChanged();
        window.FlushPendingSave();

        presenter.ViewModel.SavedBounds.Should().Be(saved);
        window.Position.Should().Be(Parked);
        window.Close();
    }

    [AvaloniaFact]
    public void AMoveSavedJustBeforeMinimizing_IsNotWrittenWhileMinimized()
    {
        // Win32's own order for a taskbar or Win+D minimize: WM_MOVE to the parked spot (state still Normal, so the
        // save timer starts), then WM_SIZE to minimized, then the timer fires.
        var (presenter, window) = OpenPlaced();
        var saved = presenter.ViewModel.SavedBounds;

        window.Position = Parked;
        window.ScheduleSave();
        window.WindowState = WindowState.Minimized;
        window.FlushPendingSave();

        presenter.ViewModel.SavedBounds.Should().Be(saved);
        window.Position.Should().Be(Parked);
        window.Close();
    }

    [AvaloniaFact]
    public void Restoring_RechecksTheWindowAgainstTheScreens()
    {
        var (presenter, window) = OpenPlaced();
        window.WindowState = WindowState.Minimized;
        window.Position = Parked;
        window.FlushPendingSave();

        // Restored somewhere no screen shows (a monitor went while it was minimized).
        window.WindowState = WindowState.Normal;
        window.FlushPendingSave();

        window.Position.X.Should().BeInRange(Primary.X, Primary.Right);
        presenter.ViewModel.SavedBounds!.X.Should().BeInRange(Primary.X, Primary.Right);
        window.Close();
    }

    private sealed class HostDouble : IPhoneScreenService
    {
        public PhoneScreenSessionState State { get; } =
            new(PhoneScreenPhase.Idle, null, null, null, null, 0, 0, 0, "screen", true);

        public event EventHandler<PhoneScreenSessionState>? StateChanged { add { } remove { } }

        public event EventHandler<PhoneScreenFrame>? FrameReady { add { } remove { } }

        public event EventHandler<PhoneScreenOffer>? OfferReceived { add { } remove { } }

        public IReadOnlyList<PhoneScreenPhone> AvailablePhones() => [new PhoneScreenPhone("phone-a", "Pixel A")];

        public Task RequestAsync(string clientId, PhoneScreenPreset preset, string? inReplyToOfferId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(string reason) => Task.CompletedTask;

        public void Tune(int fps, int bitrateKbps)
        {
        }

        public void RequestKeyframe()
        {
        }

        public PhoneScreenInputResult SendInput(PhoneScreenInput input) => PhoneScreenInputResult.NotLive;
    }
}

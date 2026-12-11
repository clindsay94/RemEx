using FluentAssertions;
using Remex.Desktop.Services.Hotkeys;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.Tests.Fakes;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Tests.ViewModels;

public sealed class PhoneWindowCardViewModelTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public PhoneWindowCardViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "remex-phone-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "phone_window.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(PhoneWindowCardViewModel Card, PhoneWindowViewModel Window)> CreateAsync(IGlobalHotkeyService hotkeys)
    {
        var window = new PhoneWindowViewModel(() => null, new PhoneWindowStore(_path), new ManualTimeProvider(), new FakeHostClipboard())
        {
            PostToUi = work => work(),
        };
        await window.LoadAsync();
        var card = new PhoneWindowCardViewModel(window, hotkeys, () => { });
        card.ApplySavedShortcut();
        return (card, window);
    }

    private static HotkeyGesture Gesture(string text)
    {
        HotkeyGesture.TryParse(text, out var gesture).Should().BeTrue();
        return gesture;
    }

    [Fact]
    public async Task TheSavedShortcutIsRegisteredAtStart()
    {
        var hotkeys = new FakeHotkeys();
        var (card, _) = await CreateAsync(hotkeys);

        hotkeys.Applied.Should().Equal(Gesture("Ctrl+Alt+P"));
        card.HotkeyEnabled.Should().BeTrue();
        card.HotkeyText.Should().Be("Ctrl+Alt+P");
        card.ShowStatus.Should().BeFalse();
    }

    [Fact]
    public async Task AClashIsShownInTheCard()
    {
        var hotkeys = new FakeHotkeys { Taken = { Gesture("Ctrl+Alt+F9") } };
        var (card, window) = await CreateAsync(hotkeys);

        card.ChangeShortcutCommand.Execute(null);
        card.StatusKey.Should().Be("PhoneWindow_ShortcutCapture");
        card.CaptureShortcut(Gesture("Ctrl+Alt+F9")).Should().BeFalse();

        card.StatusKey.Should().Be("PhoneWindow_ShortcutInUse");
        card.ShowStatus.Should().BeTrue();
        hotkeys.Applied.Last().Should().Be(Gesture("Ctrl+Alt+P"), "the old shortcut keeps working");
        card.HotkeyText.Should().Be("Ctrl+Alt+P");
        window.Settings.Hotkey.Should().Be("Ctrl+Alt+P");
    }

    [Fact]
    public async Task TurningTheShortcutOffUnregisters()
    {
        var hotkeys = new FakeHotkeys();
        var (card, window) = await CreateAsync(hotkeys);

        card.HotkeyEnabled = false;
        await window.PendingSave;

        hotkeys.Applied.Last().Should().BeNull();
        (await new PhoneWindowStore(_path).LoadAsync()).HotkeyEnabled.Should().BeFalse();

        var (reopened, _) = await CreateAsync(new FakeHotkeys());
        reopened.HotkeyEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task LinuxSaysNotAvailable()
    {
        var (card, _) = await CreateAsync(new UnavailableGlobalHotkeyService());

        card.HotkeyAvailable.Should().BeFalse();
        card.StatusKey.Should().Be("PhoneWindow_ShortcutLinux");
        card.ShowStatus.Should().BeTrue();
        card.ChangeShortcutCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task AChangedShortcutIsSavedAndApplied()
    {
        var hotkeys = new FakeHotkeys();
        var (card, window) = await CreateAsync(hotkeys);

        card.ChangeShortcutCommand.Execute(null);
        card.CaptureShortcut(Gesture("Ctrl+Shift+F9")).Should().BeTrue();
        await window.PendingSave;

        hotkeys.Applied.Last().Should().Be(Gesture("Ctrl+Shift+F9"));
        card.HotkeyText.Should().Be("Ctrl+Shift+F9");
        card.IsCapturing.Should().BeFalse();
        card.ShowStatus.Should().BeFalse();
        (await new PhoneWindowStore(_path).LoadAsync()).Hotkey.Should().Be("Ctrl+Shift+F9");
    }

    private sealed class FakeHotkeys : IGlobalHotkeyService
    {
        public List<HotkeyGesture?> Applied { get; } = [];

        public HashSet<HotkeyGesture> Taken { get; } = [];

        public bool IsAvailable => true;

        public HotkeyRegistration Status { get; private set; } = HotkeyRegistration.Disabled;

        public event EventHandler? Pressed { add { } remove { } }

        public HotkeyRegistration Apply(HotkeyGesture? gesture)
        {
            Applied.Add(gesture);
            Status = gesture is null ? HotkeyRegistration.Disabled
                : Taken.Contains(gesture.Value) ? HotkeyRegistration.InUseByAnotherApp
                : HotkeyRegistration.Registered;
            return Status;
        }

        public void Dispose()
        {
        }
    }
}

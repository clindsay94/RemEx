using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using FluentAssertions;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Hotkeys;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>The phone window's card on the Remote desktop page (RemEx-lycq5, spec §6.3).</summary>
public sealed class PhoneWindowCardRenderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remex-phone-card-render-" + Guid.NewGuid().ToString("N"));

    public PhoneWindowCardRenderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(Window Host, PhoneWindowCard Card, PhoneWindowCardViewModel ViewModel)> ShowAsync(IGlobalHotkeyService hotkeys)
    {
        var window = new PhoneWindowViewModel(() => null, new PhoneWindowStore(Path.Combine(_dir, "phone_window.json")), TimeProvider.System, new FakeHostClipboard());
        await window.LoadAsync();
        var viewModel = new PhoneWindowCardViewModel(window, hotkeys, () => { });
        viewModel.ApplySavedShortcut();

        var card = new PhoneWindowCard { DataContext = viewModel };
        var host = new Window { Width = 900, Height = 300, Content = card };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        return (host, card, viewModel);
    }

    [Theory]
    [InlineData(Key.P, KeyModifiers.Control | KeyModifiers.Alt, "Ctrl+Alt+P")]
    [InlineData(Key.F9, KeyModifiers.Control | KeyModifiers.Shift, "Ctrl+Shift+F9")]
    [InlineData(Key.D5, KeyModifiers.Meta | KeyModifiers.Alt, "Alt+Win+5")]
    public void AKeyPressBecomesAShortcut(Key key, KeyModifiers modifiers, string expected)
    {
        PhoneWindowCard.TryGesture(key, modifiers, out var gesture).Should().BeTrue();
        gesture.Format().Should().Be(expected);
    }

    [Theory]
    [InlineData(Key.LeftCtrl, KeyModifiers.Control)]
    [InlineData(Key.Space, KeyModifiers.Control)]
    public void ALoneModifierOrAnUnsupportedKeyIsNotAShortcut(Key key, KeyModifiers modifiers)
    {
        PhoneWindowCard.TryGesture(key, modifiers, out _).Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task OnLinuxTheCardSaysTheShortcutIsNotAvailable()
    {
        var (host, card, _) = await ShowAsync(new UnavailableGlobalHotkeyService());

        card.FindControl<ToggleSwitch>("ShortcutSwitch")!.IsEnabled.Should().BeFalse();
        card.FindControl<Button>("ChangeShortcutButton")!.IsEffectivelyEnabled.Should().BeFalse();
        var status = card.FindControl<TextBlock>("ShortcutStatus")!;
        status.IsEffectivelyVisible.Should().BeTrue();
        status.Text.Should().Be(LocalizationService.Instance["PhoneWindow_ShortcutLinux"]);
        host.Close();
    }

    [AvaloniaFact]
    public async Task ACapturedKeyPressIsSavedAndShown()
    {
        var hotkeys = new RecordingHotkeys();
        var (host, card, viewModel) = await ShowAsync(hotkeys);

        viewModel.ChangeShortcutCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        card.FindControl<TextBlock>("ShortcutStatus")!.Text
            .Should().Be(LocalizationService.Instance["PhoneWindow_ShortcutCapture"]);

        card.FindControl<Button>("ChangeShortcutButton")!.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.F9,
            KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift,
        });
        Dispatcher.UIThread.RunJobs();

        viewModel.IsCapturing.Should().BeFalse();
        hotkeys.Last.Should().NotBeNull();
        hotkeys.Last!.Value.Format().Should().Be("Ctrl+Shift+F9");
        card.FindControl<TextBlock>("ShortcutText")!.Text.Should().Be("Ctrl+Shift+F9");
        card.FindControl<TextBlock>("ShortcutStatus")!.IsEffectivelyVisible.Should().BeFalse();
        host.Close();
    }

    [AvaloniaFact]
    public async Task TheShortcutIsDrawnAsTheSharedKeycap()
    {
        var (host, card, _) = await ShowAsync(new RecordingHotkeys());

        var keycap = card.FindControl<TextBlock>("ShortcutText")!.Parent.Should().BeOfType<Border>().Subject;
        keycap.Classes.Should().Contain("kbd", "L-036: the shortcut uses App.axaml's Border.kbd keycap like Home and About");
        keycap.BorderThickness.Should().Be(new Thickness(1), "the kbd style draws the keycap outline");
        host.Close();
    }

    private sealed class RecordingHotkeys : IGlobalHotkeyService
    {
        public HotkeyGesture? Last { get; private set; }

        public bool IsAvailable => true;

        public HotkeyRegistration Status { get; private set; } = HotkeyRegistration.Disabled;

        public event EventHandler? Pressed { add { } remove { } }

        public HotkeyRegistration Apply(HotkeyGesture? gesture)
        {
            Last = gesture;
            Status = gesture is null ? HotkeyRegistration.Disabled : HotkeyRegistration.Registered;
            return Status;
        }

        public void Dispose()
        {
        }
    }
}

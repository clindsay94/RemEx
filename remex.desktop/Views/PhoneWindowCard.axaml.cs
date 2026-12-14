using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Remex.Desktop.Services.Hotkeys;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Views;

/// <summary>The phone window's card on the Remote desktop page.</summary>
public partial class PhoneWindowCard : UserControl
{
    public PhoneWindowCard()
    {
        InitializeComponent();

        // Tunnel, so Space or Enter pressed as the new shortcut is not taken by the focused button first.
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
    }

    private PhoneWindowCardViewModel? ViewModel => DataContext as PhoneWindowCardViewModel;

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsCapturing: true } viewModel)
            return;

        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            viewModel.CancelCapture();
            return;
        }

        // A lone modifier is the start of a combination; anything else that is not a valid shortcut
        // leaves capture armed, with the prompt still saying what is allowed.
        if (TryGesture(e.Key, e.KeyModifiers, out var gesture))
            viewModel.CaptureShortcut(gesture);
    }

    internal static bool TryGesture(Key key, KeyModifiers modifiers, out HotkeyGesture gesture)
    {
        gesture = default;
        var name = key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            >= Key.F1 and <= Key.F24 => key.ToString(),
            _ => null,
        };
        if (name is null)
            return false;

        var parts = new List<string>(5);
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Win");
        parts.Add(name);
        return HotkeyGesture.TryParse(string.Join('+', parts), out gesture);
    }
}

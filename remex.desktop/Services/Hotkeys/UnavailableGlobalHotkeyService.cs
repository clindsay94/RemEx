namespace Remex.Desktop.Services.Hotkeys;

/// <summary>The hotkey service on platforms without one RemEx can register (Linux).</summary>
public sealed class UnavailableGlobalHotkeyService : IGlobalHotkeyService
{
    public bool IsAvailable => false;

    public HotkeyRegistration Status => HotkeyRegistration.NotAvailable;

    // Never raised; the explicit accessors keep the compiler from flagging an unused event.
    public event EventHandler? Pressed
    {
        add { }
        remove { }
    }

    public HotkeyRegistration Apply(HotkeyGesture? gesture) => HotkeyRegistration.NotAvailable;

    public void Dispose()
    {
    }
}

namespace Remex.Desktop.Services.Hotkeys;

public enum HotkeyRegistration
{
    Registered,
    Disabled,
    InUseByAnotherApp,
    NotAvailable,
}

/// <summary>One system-wide shortcut, owned by RemEx while it is registered.</summary>
public interface IGlobalHotkeyService : IDisposable
{
    /// <summary>False where the platform has no global shortcuts RemEx can register (Linux, for now).</summary>
    bool IsAvailable { get; }

    HotkeyRegistration Status { get; }

    /// <summary>Raised off the UI thread when the registered shortcut is pressed.</summary>
    event EventHandler? Pressed;

    /// <summary>Replaces the registered shortcut; <c>null</c> turns it off.</summary>
    HotkeyRegistration Apply(HotkeyGesture? gesture);
}

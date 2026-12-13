namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>
/// Where the phone window last sat for one phone: position in PHYSICAL pixels, size in LOGICAL units
/// (the <see cref="TrayPlacement"/> convention).
/// </summary>
public sealed record PhoneWindowBounds(double X, double Y, double Width, double Height, bool IsPinned);

/// <summary>The phone window's own settings, kept in <c>phone_window.json</c> rather than the client settings.</summary>
public sealed record PhoneWindowSettings
{
    public const string DefaultPreset = "Balanced";
    public const string DefaultHotkey = "Ctrl+Alt+P";

    public string Preset { get; init; } = DefaultPreset;

    public bool HotkeyEnabled { get; init; } = true;

    public string Hotkey { get; init; } = DefaultHotkey;

    public string? LastPhoneClientId { get; init; }

    /// <summary>Saved bounds per phone, keyed by the phone's client id.</summary>
    public Dictionary<string, PhoneWindowBounds> Phones { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Client ids of the phones whose control the person paused on this PC.</summary>
    public HashSet<string> ControlPausedPhones { get; init; } = new(StringComparer.Ordinal);

    public PhoneMouseButtons MouseButtons { get; init; } = new();

    /// <summary>Only the picture in its frame: no toolbar, no navigation row.</summary>
    public bool ScreenOnly { get; init; }
}

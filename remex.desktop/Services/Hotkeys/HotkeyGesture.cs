namespace Remex.Desktop.Services.Hotkeys;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>
/// A system-wide shortcut as the user sees it ("Ctrl+Alt+P"). Keys are A-Z, 0-9 and F1-F24, and at least
/// one of Ctrl, Alt or Win is required, so a shortcut can never swallow ordinary typing.
/// </summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, string Key)
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;

    private const HotkeyModifiers Required = HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win;

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var modifiers = HotkeyModifiers.None;
        string? key = null;
        foreach (var raw in text.Split('+'))
        {
            var part = raw.Trim();
            if (part.Length == 0)
                return false;

            var modifier = ModifierFrom(part);
            if (modifier != HotkeyModifiers.None)
            {
                modifiers |= modifier;
                continue;
            }

            if (key is not null || NormaliseKey(part) is not { } normalised)
                return false;

            key = normalised;
        }

        if (key is null || (modifiers & Required) == HotkeyModifiers.None)
            return false;

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    /// <summary>The canonical text: Ctrl, Alt, Shift, Win, then the key.</summary>
    public string Format()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(Key);
        return string.Join('+', parts);
    }

    /// <summary>The <c>RegisterHotKey</c> modifiers (without <c>MOD_NOREPEAT</c>) and virtual-key code.</summary>
    public bool TryToWin32(out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (Key is null || NormaliseKey(Key) is not { } key || key != Key)
            return false;

        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) modifiers |= ModControl;
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) modifiers |= ModAlt;
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) modifiers |= ModShift;
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) modifiers |= ModWin;

        // VK_0..VK_9 and VK_A..VK_Z equal their ASCII codes; VK_F1 is 0x70 and F1-F24 are contiguous.
        virtualKey = key.Length == 1 ? key[0] : 0x70u + uint.Parse(key.AsSpan(1)) - 1;
        return true;
    }

    private static HotkeyModifiers ModifierFrom(string part) => part.ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" => HotkeyModifiers.Ctrl,
        "ALT" => HotkeyModifiers.Alt,
        "SHIFT" => HotkeyModifiers.Shift,
        "WIN" or "WINDOWS" => HotkeyModifiers.Win,
        _ => HotkeyModifiers.None,
    };

    private static string? NormaliseKey(string part)
    {
        var upper = part.ToUpperInvariant();
        if (upper.Length == 1 && (upper[0] is >= 'A' and <= 'Z' || upper[0] is >= '0' and <= '9'))
            return upper;

        if (upper.Length is 2 or 3 && upper[0] == 'F' && char.IsAsciiDigit(upper[1]) && upper[1] != '0'
            && int.TryParse(upper.AsSpan(1), out var number) && number is >= 1 and <= 24)
        {
            return "F" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return null;
    }
}

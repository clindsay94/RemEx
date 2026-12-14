using System.Text;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Desktop.Services.PhoneScreen;

public enum PhoneKey { Enter, Backspace, Delete, Left, Right, Up, Down, Tab, Escape, F6, V, K, C, F, Other }

/// <summary>What the picture does with a key press.</summary>
/// <remarks>
/// <see cref="PassThrough"/> leaves the KeyDown unhandled, because Win32 drops the character of a handled
/// KeyDown and the text would never reach <see cref="PhoneKeyMapper.Text"/>.
/// </remarks>
public enum PhoneKeyAction { PassThrough, Send, Paste, Swallow, LeavePicture }

public readonly record struct PhoneKeyResult(PhoneKeyAction Action, PhoneScreenInput? Input);

/// <summary>
/// Turns keys and typed text over the phone picture into <see cref="PhoneScreenInput"/> (key repeat and
/// shortcuts in <c>docs/PLAN-PHONE-WINDOW-PHASE-2.md</c>, cross-unit contract). Pure; UI thread only.
/// </summary>
public sealed class PhoneKeyMapper
{
    /// <summary>UTF-16 units one paste may send, after CRLF becomes LF.</summary>
    public const int MaxPasteLength = 32_768;

    private const int ShiftMeta = 1;
    private const int CtrlMeta = 2;
    private const int AltMeta = 4;

    // Avalonia's KeyEventArgs has no repeat flag, so a key that sends once per press is remembered until its KeyUp.
    private readonly HashSet<PhoneKey> _held = [];
    private char? _pendingHigh;

    public PhoneKeyResult KeyDown(PhoneKey key, bool shift, bool ctrl, bool alt)
    {
        // AltGr arrives as Ctrl+Alt, so a shortcut needs Ctrl without Alt or AltGr letters stop being text.
        var shortcut = ctrl && !alt;
        var meta = (shift ? ShiftMeta : 0) | (ctrl ? CtrlMeta : 0) | (alt ? AltMeta : 0);

        return key switch
        {
            PhoneKey.F6 => new PhoneKeyResult(PhoneKeyAction.LeavePicture, null),
            PhoneKey.Escape => Once(key, PhoneKeyAction.Send, new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Back)),
            PhoneKey.Enter => Once(key, PhoneKeyAction.Send, Key(PhoneScreenKeyNames.Enter, meta)),
            PhoneKey.Tab => Once(key, PhoneKeyAction.Send, Key(PhoneScreenKeyNames.Tab, meta)),
            PhoneKey.Backspace => Send(Key(PhoneScreenKeyNames.Backspace, meta)),
            PhoneKey.Delete => Send(Key(PhoneScreenKeyNames.Delete, meta)),
            PhoneKey.Left => Send(Key(PhoneScreenKeyNames.ArrowLeft, meta)),
            PhoneKey.Right => Send(Key(PhoneScreenKeyNames.ArrowRight, meta)),
            PhoneKey.Up => Send(Key(PhoneScreenKeyNames.ArrowUp, meta)),
            PhoneKey.Down => Send(Key(PhoneScreenKeyNames.ArrowDown, meta)),
            PhoneKey.V when shortcut => Once(key, PhoneKeyAction.Paste, null),
            PhoneKey.F when shortcut => Once(key, PhoneKeyAction.Send, new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.AllApps)),
            PhoneKey.K or PhoneKey.C when shortcut => new PhoneKeyResult(PhoneKeyAction.Swallow, null),
            _ => new PhoneKeyResult(PhoneKeyAction.PassThrough, null),
        };
    }

    public void KeyUp(PhoneKey key) => _held.Remove(key);

    /// <summary>Forgets held keys, for when focus leaves the picture and their KeyUp will never come.</summary>
    public void Reset()
    {
        _held.Clear();
        _pendingHigh = null;
    }

    /// <summary>
    /// Typed text as ordered inputs, each within the wire's limit; empty when nothing is printable. Control
    /// characters are dropped: Enter, Tab and the Ctrl letters already went as keys, so they would type twice.
    /// </summary>
    public IReadOnlyList<PhoneScreenInput> Text(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        // Win32 can deliver an emoji as two TextInput halves; the wire refuses either half alone.
        if (_pendingHigh is { } high && char.IsLowSurrogate(text[0]))
            text = string.Concat(high.ToString(), text);

        _pendingHigh = null;
        if (char.IsHighSurrogate(text[^1]))
        {
            _pendingHigh = text[^1];
            text = text[..^1];
        }

        return ToTextInputs(Clean(text, paste: false));
    }

    /// <summary>
    /// A clipboard paste as ordered text inputs, each within the wire's limit. Over
    /// <see cref="MaxPasteLength"/> nothing is sent and <paramref name="tooLong"/> is set.
    /// </summary>
    public static IReadOnlyList<PhoneScreenInput> Paste(string? clipboard, out bool tooLong)
    {
        tooLong = false;
        if (string.IsNullOrEmpty(clipboard))
            return [];

        var text = Clean(clipboard.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), paste: true);
        if (text.Length > MaxPasteLength)
        {
            tooLong = true;
            return [];
        }

        return ToTextInputs(text);
    }

    private static PhoneScreenInput[] ToTextInputs(string text) =>
        PhoneScreenInputValidation.SplitText(text)
            .Select(piece => new PhoneScreenInput(PhoneScreenInputKinds.Text, Text: piece))
            .ToArray();

    private static PhoneScreenInput Key(string keyName, int meta) =>
        new(PhoneScreenInputKinds.Key, KeyName: keyName, Meta: meta);

    private static PhoneKeyResult Send(PhoneScreenInput input) => new(PhoneKeyAction.Send, input);

    private PhoneKeyResult Once(PhoneKey key, PhoneKeyAction action, PhoneScreenInput? input) =>
        _held.Add(key) ? new PhoneKeyResult(action, input) : new PhoneKeyResult(PhoneKeyAction.Swallow, null);

    // A paste keeps line breaks and marks a lone surrogate with U+FFFD; typed text drops both.
    private static string Clean(string text, bool paste)
    {
        var clean = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsControl(c) && !(paste && c is '\n' or '\t'))
                continue;

            if (char.IsSurrogate(c))
            {
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    clean.Append(c).Append(text[++i]);
                    continue;
                }

                if (!paste)
                    continue;

                c = '�';
            }

            clean.Append(c);
        }

        return clean.ToString();
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Encodings.Web;
using Remex.Core.Guards;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Serialization;

namespace Remex.Core.Validation;

/// <summary>
/// What the PC lets onto the wire as <c>phone_screen_input</c> (RemEx-lycq5, the cross-unit contract in
/// <c>docs/specs/phone-window-contract.md</c>). The phone re-checks every rule itself.
/// </summary>
/// <remarks>
/// Errors are short English for the log, never shown to the user. NativeAOT-safe: no reflection, no regex.
/// </remarks>
public static class PhoneScreenInputValidation
{
    /// <summary>UTF-16 units in one <c>text</c> input, after CRLF becomes LF.</summary>
    public const int MaxTextLength = 4096;

    /// <summary>
    /// The most one <c>text</c> may take as an escaped JSON string in UTF-8. The phone drops an uplink frame over
    /// 16 KiB, and 4096 units of emoji escape to about 24 KiB; the last KiB is room for the envelope.
    /// </summary>
    public const int MaxTextJsonBytes = 15 * 1024;

    public const int MinLongPressMs = 300;
    public const int MaxLongPressMs = 3000;
    public const int MinSwipeMs = 30;
    public const int MaxSwipeMs = 3000;
    public const int MinPinchMs = 50;
    public const int MaxPinchMs = 1000;

    public const float MaxScrollDetents = 10f;
    public const float MinPinchScale = 0.25f;
    public const float MaxPinchScale = 4f;

    /// <summary>A pinch closer to 1 than this is no pinch at all.</summary>
    public const float MinPinchChange = 0.01f;

    // 1.01f - 1f is 0.0099999905f, a hair under MinPinchChange; without this the boundary itself is refused.
    private const float PinchChangeTolerance = 1e-6f;

    /// <summary>Shift (1), Ctrl (2) and Alt (4).</summary>
    public const int MaxMeta = 7;

    [Flags]
    private enum Fields
    {
        None = 0,
        X = 1 << 0,
        Y = 1 << 1,
        X2 = 1 << 2,
        Y2 = 1 << 3,
        DurationMs = 1 << 4,
        Dy = 1 << 5,
        Scale = 1 << 6,
        KeyName = 1 << 7,
        Meta = 1 << 8,
        Text = 1 << 9,
        Phase = 1 << 10,
    }

    private static readonly (Fields Field, string Name)[] WireNames =
    [
        (Fields.X, "x"), (Fields.Y, "y"), (Fields.X2, "x2"), (Fields.Y2, "y2"), (Fields.DurationMs, "durationMs"),
        (Fields.Dy, "dy"), (Fields.Scale, "scale"), (Fields.KeyName, "keyName"), (Fields.Meta, "meta"), (Fields.Text, "text"),
        (Fields.Phase, "phase"),
    ];

    /// <summary>
    /// Checks <paramref name="input"/> against its kind and returns the copy to send: coordinates clamped
    /// into 0..1 and CRLF turned into LF. An omitted optional duration stays omitted; the phone applies its default.
    /// </summary>
    public static bool TryNormalize(
        PhoneScreenInputPayload? input,
        [NotNullWhen(true)] out PhoneScreenInputPayload? normalized,
        [NotNullWhen(false)] out string? error)
    {
        normalized = null;
        error = input switch
        {
            null => "missing payload",
            _ when !PhoneScreenValidation.IsWellFormedId(input.SessionId) => "malformed sessionId",
            _ when input.Seq < 1 => $"seq {input.Seq} is below 1",
            _ when input.StreamSerial < 0 => "negative streamSerial",
            _ => null,
        };
        if (error is not null)
        {
            return false;
        }

        if (!TryGetFields(input!.Kind, out var required, out var optional))
        {
            error = "unknown kind";
            return false;
        }

        var present = Present(input);
        var foreign = present & ~(required | optional);
        if (foreign != Fields.None)
        {
            error = $"{input.Kind} does not use {Describe(foreign)}";
            return false;
        }

        var missing = required & ~present;
        if (missing != Fields.None)
        {
            error = $"{input.Kind} needs {Describe(missing)}";
            return false;
        }

        if (!TryUnit(input.X, out var x) || !TryUnit(input.Y, out var y) || !TryUnit(input.X2, out var x2) || !TryUnit(input.Y2, out var y2))
        {
            error = "non-finite coordinate";
            return false;
        }

        var text = input.Text;
        error = input.Kind switch
        {
            PhoneScreenInputKinds.Touch when !IsTouchPhase(input.Phase) => "unknown phase",
            PhoneScreenInputKinds.LongPress when input.DurationMs is < MinLongPressMs or > MaxLongPressMs =>
                $"durationMs outside {MinLongPressMs}..{MaxLongPressMs}",
            PhoneScreenInputKinds.Swipe when input.DurationMs is < MinSwipeMs or > MaxSwipeMs =>
                $"durationMs outside {MinSwipeMs}..{MaxSwipeMs}",
            PhoneScreenInputKinds.Scroll when input.Dy is not { } dy || !float.IsFinite(dy) || dy == 0f || Math.Abs(dy) > MaxScrollDetents =>
                $"dy must be non-zero and within ±{MaxScrollDetents}",
            PhoneScreenInputKinds.Pinch when input.Scale is not { } scale || !float.IsFinite(scale)
                || scale < MinPinchScale || scale > MaxPinchScale || Math.Abs(scale - 1f) < MinPinchChange - PinchChangeTolerance =>
                $"scale outside {MinPinchScale}..{MaxPinchScale} or too close to 1",
            PhoneScreenInputKinds.Pinch when input.DurationMs is < MinPinchMs or > MaxPinchMs =>
                $"durationMs outside {MinPinchMs}..{MaxPinchMs}",
            PhoneScreenInputKinds.Global when !IsGlobalKey(input.KeyName) => "unknown global keyName",
            PhoneScreenInputKinds.Key when !IsKeyName(input.KeyName) => "unknown keyName",
            PhoneScreenInputKinds.Key when input.Meta is < 0 or > MaxMeta => $"meta outside 0..{MaxMeta}",
            PhoneScreenInputKinds.Text => TryNormalizeText(input.Text!, out text),
            _ => null,
        };
        if (error is not null)
        {
            return false;
        }

        normalized = input with { X = x, Y = y, X2 = x2, Y2 = y2, Text = text };
        return true;
    }

    /// <summary>
    /// Cuts a paste into pieces of <see cref="MaxTextLength"/> units and <see cref="MaxTextJsonBytes"/> escaped
    /// bytes or fewer, never inside a surrogate pair or a CRLF, so each piece passes <see cref="TryNormalize"/>
    /// on its own. Joined, the pieces are <paramref name="text"/>.
    /// </summary>
    public static IReadOnlyList<string> SplitText(string text)
    {
        Guard.NotNull(text);

        var pieces = new List<string>(text.Length / MaxTextLength + 1);
        var start = 0;
        while (start < text.Length)
        {
            var end = start;
            var bytes = 0;
            while (end < text.Length)
            {
                var cost = EscapedBytes(text, end, out var units);
                if (end - start + units > MaxTextLength || bytes + cost > MaxTextJsonBytes)
                {
                    break;
                }

                bytes += cost;
                end += units;
            }

            if (end < text.Length && end - start > 1 && text[end - 1] == '\r' && text[end] == '\n')
            {
                end--;
            }

            pieces.Add(text[start..end]);
            start = end;
        }

        return pieces;
    }

    /// <summary>
    /// An upper bound on the UTF-8 bytes the character at <paramref name="index"/> takes inside a JSON string
    /// written by <see cref="MessageSerializer"/>: an escaped one as <c>\uXXXX</c>, which no escape exceeds.
    /// </summary>
    private static int EscapedBytes(string text, int index, out int units)
    {
        var encoder = RemexJsonSerializerContext.Relaxed.Options.Encoder ?? JavaScriptEncoder.Default;
        var c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            units = 2;
            return encoder.WillEncode(char.ConvertToUtf32(c, text[index + 1])) ? 12 : 4;
        }

        units = 1;
        if (char.IsSurrogate(c) || encoder.WillEncode(c))
        {
            return 6;
        }

        return c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
    }

    private static int EscapedBytes(string text)
    {
        var bytes = 0;
        for (var i = 0; i < text.Length;)
        {
            bytes += EscapedBytes(text, i, out var units);
            i += units;
        }

        return bytes;
    }

    private static string? TryNormalizeText(string raw, out string text)
    {
        text = raw.Contains('\r', StringComparison.Ordinal) ? raw.Replace("\r\n", "\n", StringComparison.Ordinal) : raw;
        if (text.Length is 0 or > MaxTextLength)
        {
            return $"text must be 1..{MaxTextLength} UTF-16 units";
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                    continue;
                }

                return "lone surrogate in text";
            }

            if (char.IsLowSurrogate(c))
            {
                return "lone surrogate in text";
            }

            if (c < ' ' && c is not ('\n' or '\t'))
            {
                return "control character in text";
            }
        }

        return EscapedBytes(text) > MaxTextJsonBytes ? $"text is over {MaxTextJsonBytes} bytes as JSON" : null;
    }

    private static bool TryUnit(float? value, out float? unit)
    {
        if (value is not { } v)
        {
            unit = null;
            return true;
        }

        var finite = CoordinateValidation.TryClampUnit(v, out var clamped);
        unit = clamped;
        return finite;
    }

    private static bool TryGetFields(string? kind, out Fields required, out Fields optional)
    {
        optional = Fields.None;
        required = kind switch
        {
            PhoneScreenInputKinds.Touch => Fields.Phase | Fields.X | Fields.Y,
            PhoneScreenInputKinds.Tap => Fields.X | Fields.Y,
            PhoneScreenInputKinds.LongPress => Fields.X | Fields.Y,
            PhoneScreenInputKinds.Swipe => Fields.X | Fields.Y | Fields.X2 | Fields.Y2 | Fields.DurationMs,
            PhoneScreenInputKinds.Scroll => Fields.X | Fields.Y | Fields.Dy,
            PhoneScreenInputKinds.Pinch => Fields.X | Fields.Y | Fields.Scale,
            PhoneScreenInputKinds.Global => Fields.KeyName,
            PhoneScreenInputKinds.Key => Fields.KeyName | Fields.Meta,
            PhoneScreenInputKinds.Text => Fields.Text,
            _ => Fields.None,
        };
        if (kind is PhoneScreenInputKinds.LongPress or PhoneScreenInputKinds.Pinch)
        {
            optional = Fields.DurationMs;
        }

        return required != Fields.None;
    }

    private static Fields Present(PhoneScreenInputPayload input)
    {
        var present = Fields.None;
        if (input.X is not null) present |= Fields.X;
        if (input.Y is not null) present |= Fields.Y;
        if (input.X2 is not null) present |= Fields.X2;
        if (input.Y2 is not null) present |= Fields.Y2;
        if (input.DurationMs is not null) present |= Fields.DurationMs;
        if (input.Dy is not null) present |= Fields.Dy;
        if (input.Scale is not null) present |= Fields.Scale;
        if (input.KeyName is not null) present |= Fields.KeyName;
        if (input.Meta is not null) present |= Fields.Meta;
        if (input.Text is not null) present |= Fields.Text;
        if (input.Phase is not null) present |= Fields.Phase;
        return present;
    }

    private static string Describe(Fields fields)
    {
        var names = new StringBuilder();
        foreach (var (field, name) in WireNames)
        {
            if ((fields & field) != 0)
            {
                names.Append(names.Length == 0 ? string.Empty : ", ").Append(name);
            }
        }

        return names.ToString();
    }

    private static bool IsTouchPhase(string? phase) => phase is
        PhoneScreenTouchPhases.Down or PhoneScreenTouchPhases.Move or PhoneScreenTouchPhases.Up or PhoneScreenTouchPhases.Cancel;

    private static bool IsGlobalKey(string? name) => name is
        PhoneScreenGlobalKeys.Back or PhoneScreenGlobalKeys.Home or PhoneScreenGlobalKeys.Recents
        or PhoneScreenGlobalKeys.Notifications or PhoneScreenGlobalKeys.Lock or PhoneScreenGlobalKeys.AllApps;

    private static bool IsKeyName(string? name) => name is
        PhoneScreenKeyNames.Enter or PhoneScreenKeyNames.Backspace or PhoneScreenKeyNames.Delete
        or PhoneScreenKeyNames.ArrowLeft or PhoneScreenKeyNames.ArrowRight or PhoneScreenKeyNames.ArrowUp
        or PhoneScreenKeyNames.ArrowDown or PhoneScreenKeyNames.Tab or PhoneScreenKeyNames.Escape;
}

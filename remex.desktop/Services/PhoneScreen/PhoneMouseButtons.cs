using System.Text.Json;
using System.Text.Json.Serialization;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>What a remappable mouse button does over the phone picture. The order is the settings list's.</summary>
[JsonConverter(typeof(PhoneMouseActionJsonConverter))]
public enum PhoneMouseAction
{
    /// <summary>A long press where the pointer went down.</summary>
    LongPress,
    Back,
    Home,
    Recents,
    Notifications,
    /// <summary>The phone's app search (global <see cref="PhoneScreenGlobalKeys.AllApps"/>).</summary>
    Search,
    Nothing,
}

/// <summary>
/// What the right, middle, back (XButton1) and forward (XButton2) mouse buttons do over the phone picture.
/// The left button is not here: it always taps, holds and drags.
/// </summary>
public sealed record PhoneMouseButtons
{
    public PhoneMouseAction Right { get; init; } = PhoneMouseAction.LongPress;

    public PhoneMouseAction Middle { get; init; } = PhoneMouseAction.Home;

    public PhoneMouseAction XButton1 { get; init; } = PhoneMouseAction.Back;

    public PhoneMouseAction XButton2 { get; init; } = PhoneMouseAction.Recents;

    /// <summary>The action for <paramref name="button"/>; the left button has none.</summary>
    public PhoneMouseAction For(PhonePointerButton button) => button switch
    {
        PhonePointerButton.Right => Right,
        PhonePointerButton.Middle => Middle,
        PhonePointerButton.XButton1 => XButton1,
        PhonePointerButton.XButton2 => XButton2,
        _ => PhoneMouseAction.Nothing,
    };

    /// <summary>Every unknown action (a hand-edited or newer file) replaced by that button's default.</summary>
    public PhoneMouseButtons Normalise()
    {
        var defaults = new PhoneMouseButtons();
        return new PhoneMouseButtons
        {
            Right = Known(Right) ? Right : defaults.Right,
            Middle = Known(Middle) ? Middle : defaults.Middle,
            XButton1 = Known(XButton1) ? XButton1 : defaults.XButton1,
            XButton2 = Known(XButton2) ? XButton2 : defaults.XButton2,
        };
    }

    /// <summary>The input <paramref name="action"/> sends for a press that began at (<paramref name="nx"/>, <paramref name="ny"/>).</summary>
    public static PhoneScreenInput? ToInput(PhoneMouseAction action, float nx, float ny) => action switch
    {
        PhoneMouseAction.LongPress => new PhoneScreenInput(PhoneScreenInputKinds.LongPress, nx, ny),
        PhoneMouseAction.Back => Global(PhoneScreenGlobalKeys.Back),
        PhoneMouseAction.Home => Global(PhoneScreenGlobalKeys.Home),
        PhoneMouseAction.Recents => Global(PhoneScreenGlobalKeys.Recents),
        PhoneMouseAction.Notifications => Global(PhoneScreenGlobalKeys.Notifications),
        PhoneMouseAction.Search => Global(PhoneScreenGlobalKeys.AllApps),
        _ => null,
    };

    private static PhoneScreenInput Global(string keyName) => new(PhoneScreenInputKinds.Global, KeyName: keyName);

    private static bool Known(PhoneMouseAction action) => Enum.IsDefined(action);
}

/// <summary>
/// Writes <see cref="PhoneMouseAction"/> as its camelCase name. An unknown name reads as an undefined value instead
/// of failing the whole file, so <see cref="PhoneMouseButtons.Normalise"/> can put that one button back.
/// </summary>
public sealed class PhoneMouseActionJsonConverter : JsonConverter<PhoneMouseAction>
{
    private const PhoneMouseAction Unknown = (PhoneMouseAction)(-1);

    public override PhoneMouseAction Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return Enum.TryParse<PhoneMouseAction>(reader.GetString(), ignoreCase: true, out var named) && Enum.IsDefined(named)
                    ? named
                    : Unknown;
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var number) && Enum.IsDefined((PhoneMouseAction)number) ? (PhoneMouseAction)number : Unknown;
            default:
                reader.Skip();
                return Unknown;
        }
    }

    public override void Write(Utf8JsonWriter writer, PhoneMouseAction value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
}

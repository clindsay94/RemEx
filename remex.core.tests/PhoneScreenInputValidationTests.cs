using System.Text;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Core.Tests;

/// <summary>
/// What the PC lets onto the wire as <c>phone_screen_input</c> (RemEx-lycq5, phase 2 cross-unit contract).
/// The phone re-checks every rule itself; these pin the PC's half so the two agree.
/// </summary>
public class PhoneScreenInputValidationTests
{
    private static PhoneScreenInputPayload Input(string kind) => new()
    {
        SessionId = "req-1",
        Seq = 1,
        StreamSerial = 1,
        Kind = kind,
    };

    private static PhoneScreenInputPayload Tap() => Input(PhoneScreenInputKinds.Tap) with { X = 0.5f, Y = 0.5f };

    private static PhoneScreenInputPayload LongPress(int? durationMs = null) =>
        Input(PhoneScreenInputKinds.LongPress) with { X = 0.5f, Y = 0.5f, DurationMs = durationMs };

    private static PhoneScreenInputPayload Swipe(int durationMs = 300) =>
        Input(PhoneScreenInputKinds.Swipe) with { X = 0.1f, Y = 0.9f, X2 = 0.1f, Y2 = 0.2f, DurationMs = durationMs };

    private static PhoneScreenInputPayload Scroll(float dy = -2f) =>
        Input(PhoneScreenInputKinds.Scroll) with { X = 0.5f, Y = 0.5f, Dy = dy };

    private static PhoneScreenInputPayload Pinch(float scale = 1.25f, int? durationMs = null) =>
        Input(PhoneScreenInputKinds.Pinch) with { X = 0.5f, Y = 0.5f, Scale = scale, DurationMs = durationMs };

    private static PhoneScreenInputPayload Global(string keyName) => Input(PhoneScreenInputKinds.Global) with { KeyName = keyName };

    private static PhoneScreenInputPayload Key(string keyName, int? meta = 0) =>
        Input(PhoneScreenInputKinds.Key) with { KeyName = keyName, Meta = meta };

    private static PhoneScreenInputPayload Text(string text) => Input(PhoneScreenInputKinds.Text) with { Text = text };

    private static PhoneScreenInputPayload Touch(string? phase) =>
        Input(PhoneScreenInputKinds.Touch) with { X = 0.5f, Y = 0.5f, Phase = phase };

    private static void AssertRefused(PhoneScreenInputPayload? input)
    {
        Assert.False(PhoneScreenInputValidation.TryNormalize(input, out var normalized, out var error));
        Assert.Null(normalized);
        Assert.False(string.IsNullOrEmpty(error));
    }

    private static PhoneScreenInputPayload AssertAccepted(PhoneScreenInputPayload input)
    {
        Assert.True(PhoneScreenInputValidation.TryNormalize(input, out var normalized, out var error), error);
        Assert.Null(error);
        return normalized!;
    }

    public static IEnumerable<PhoneScreenInputPayload> OneOfEachShape()
    {
        yield return Tap();
        yield return LongPress();
        yield return LongPress(600);
        yield return Swipe();
        yield return Scroll();
        yield return Pinch();
        yield return Pinch(0.8f, 200);
        foreach (var name in new[] { "back", "home", "recents", "notifications", "lock", "allApps" })
        {
            yield return Global(name);
        }

        foreach (var name in new[] { "Enter", "Backspace", "Delete", "ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Tab", "Escape" })
        {
            yield return Key(name);
        }

        yield return Text("hello, phone");
        foreach (var phase in new[] { "down", "move", "up", "cancel" })
        {
            yield return Touch(phase);
        }
    }

    [Fact]
    public void EveryKindAcceptsItsOwnFields()
    {
        var shapes = OneOfEachShape().ToList();
        Assert.Equal(
            new[] { "global", "key", "longPress", "pinch", "scroll", "swipe", "tap", "text", "touch" },
            shapes.Select(s => s.Kind).Distinct().OrderBy(k => k, StringComparer.Ordinal));

        foreach (var input in shapes)
        {
            Assert.Equal(input, AssertAccepted(input));
        }
    }

    [Theory]
    [InlineData("x", float.NaN)]
    [InlineData("y", float.NaN)]
    [InlineData("x2", float.NaN)]
    [InlineData("y2", float.NaN)]
    [InlineData("dy", float.NaN)]
    [InlineData("scale", float.NaN)]
    [InlineData("x", float.PositiveInfinity)]
    [InlineData("y", float.NegativeInfinity)]
    [InlineData("x2", float.NegativeInfinity)]
    [InlineData("y2", float.PositiveInfinity)]
    [InlineData("dy", float.PositiveInfinity)]
    [InlineData("scale", float.PositiveInfinity)]
    public void ANonFiniteFloatIsRefused(string field, float value)
    {
        var input = field switch
        {
            "x" => Swipe() with { X = value },
            "y" => Swipe() with { Y = value },
            "x2" => Swipe() with { X2 = value },
            "y2" => Swipe() with { Y2 = value },
            "dy" => Scroll(value),
            "scale" => Pinch(value),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        AssertRefused(input);
    }

    [Fact]
    public void AnOutOfRangeCoordinateClampsToTheEdge()
    {
        var normalized = AssertAccepted(Swipe() with { X = -0.5f, Y = 1.5f, X2 = 7f, Y2 = -0.0001f });

        Assert.Equal(0f, normalized.X);
        Assert.Equal(1f, normalized.Y);
        Assert.Equal(1f, normalized.X2);
        Assert.Equal(0f, normalized.Y2);

        var edges = AssertAccepted(Tap() with { X = 0f, Y = 1f });
        Assert.Equal(0f, edges.X);
        Assert.Equal(1f, edges.Y);

        Assert.True(CoordinateValidation.TryClampUnit(-3f, out var unit));
        Assert.Equal(0f, unit);
        Assert.True(CoordinateValidation.TryClampUnit(0.25f, out unit));
        Assert.Equal(0.25f, unit);
        Assert.False(CoordinateValidation.TryClampUnit(float.NaN, out _));
        Assert.False(CoordinateValidation.TryClampUnit(float.NegativeInfinity, out _));
    }

    [Fact]
    public void NegativeZeroIsSentAsZero()
    {
        Assert.True(CoordinateValidation.TryClampUnit(-0f, out var unit));
        Assert.False(float.IsNegative(unit));

        var normalized = AssertAccepted(Tap() with { X = -0f, Y = -0f });
        Assert.False(float.IsNegative(normalized.X!.Value));
        var json = Encoding.UTF8.GetString(MessageSerializer.Serialize(new RemexMessage
        {
            Type = MessageTypes.PhoneScreenInput,
            PhoneScreenInput = normalized,
        }));
        Assert.DoesNotContain(":-0", json, StringComparison.Ordinal);
    }

    public static TheoryData<string, PhoneScreenInputPayload> MissingFields() => new()
    {
        { "tap without y", Tap() with { Y = null } },
        { "tap without x", Tap() with { X = null } },
        { "longPress without x", LongPress() with { X = null } },
        { "swipe without x2", Swipe() with { X2 = null } },
        { "swipe without y2", Swipe() with { Y2 = null } },
        { "swipe without durationMs", Swipe() with { DurationMs = null } },
        { "scroll without dy", Scroll() with { Dy = null } },
        { "pinch without scale", Pinch() with { Scale = null } },
        { "global without keyName", Global("back") with { KeyName = null } },
        { "key without keyName", Key("Enter") with { KeyName = null } },
        { "key without meta", Key("Enter", meta: null) },
        { "text without text", Text("a") with { Text = null } },
        { "text with empty text", Text(string.Empty) },
        { "touch without phase", Touch(null) },
        { "touch without x", Touch("down") with { X = null } },
        { "touch without y", Touch("cancel") with { Y = null } },
    };

    [Theory]
    [MemberData(nameof(MissingFields))]
    public void AKindMissingARequiredFieldIsRefused(string label, PhoneScreenInputPayload input)
    {
        Assert.NotEmpty(label);
        AssertRefused(input);
    }

    public static TheoryData<string, PhoneScreenInputPayload> ForeignFields() => new()
    {
        { "tap with x2", Tap() with { X2 = 0.5f } },
        { "tap with durationMs", Tap() with { DurationMs = 50 } },
        { "tap with meta 0", Tap() with { Meta = 0 } },
        { "tap with text", Tap() with { Text = "a" } },
        { "longPress with scale", LongPress() with { Scale = 2f } },
        { "swipe with keyName", Swipe() with { KeyName = "back" } },
        { "scroll with scale", Scroll() with { Scale = 2f } },
        { "scroll with durationMs", Scroll() with { DurationMs = 300 } },
        { "pinch with dy", Pinch() with { Dy = 1f } },
        { "global with meta", Global("home") with { Meta = 1 } },
        { "global with x", Global("home") with { X = 0.5f } },
        { "key with text", Key("Enter") with { Text = "a" } },
        { "text with x", Text("a") with { X = 0.5f } },
        { "text with keyName", Text("a") with { KeyName = "Enter" } },
        { "touch with durationMs", Touch("down") with { DurationMs = 300 } },
        { "touch with x2", Touch("move") with { X2 = 0.5f } },
        { "touch with dy", Touch("move") with { Dy = 1f } },
        { "tap with phase", Tap() with { Phase = "down" } },
        { "swipe with phase", Swipe() with { Phase = "move" } },
        { "key with phase", Key("Enter") with { Phase = "up" } },
    };

    [Theory]
    [MemberData(nameof(ForeignFields))]
    public void AFieldTheKindDoesNotUseIsRefused(string label, PhoneScreenInputPayload input)
    {
        Assert.NotEmpty(label);
        AssertRefused(input);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Down")]
    [InlineData("press")]
    [InlineData("lift")]
    [InlineData(" up")]
    public void AnUnknownTouchPhaseIsRefused(string phase) => AssertRefused(Touch(phase));

    [Fact]
    public void ATouchClampsLikeATap()
    {
        var normalized = AssertAccepted(Touch("move") with { X = -0.2f, Y = 1.7f });
        Assert.Equal(0f, normalized.X);
        Assert.Equal(1f, normalized.Y);
        Assert.Equal("move", normalized.Phase);
        AssertRefused(Touch("move") with { X = float.NaN });
    }

    [Fact]
    public void DurationsAreBounded()
    {
        AssertAccepted(LongPress(300));
        AssertAccepted(LongPress(3000));
        AssertRefused(LongPress(299));
        AssertRefused(LongPress(3001));

        AssertAccepted(Swipe(30));
        AssertAccepted(Swipe(3000));
        AssertRefused(Swipe(29));
        AssertRefused(Swipe(3001));
        AssertRefused(Swipe(-1));

        AssertAccepted(Pinch(durationMs: 50));
        AssertAccepted(Pinch(durationMs: 1000));
        AssertRefused(Pinch(durationMs: 49));
        AssertRefused(Pinch(durationMs: 1001));

        // Omitted means the phone's default, so it stays omitted rather than being filled in here.
        Assert.Null(AssertAccepted(LongPress()).DurationMs);
        Assert.Null(AssertAccepted(Pinch()).DurationMs);
    }

    [Fact]
    public void ScrollAndPinchAreBounded()
    {
        AssertAccepted(Scroll(10f));
        AssertAccepted(Scroll(-10f));
        AssertAccepted(Scroll(0.5f));
        AssertRefused(Scroll(0f));
        AssertRefused(Scroll(10.01f));
        AssertRefused(Scroll(-11f));

        AssertAccepted(Pinch(0.25f));
        AssertAccepted(Pinch(4f));
        AssertAccepted(Pinch(1.02f));
        AssertAccepted(Pinch(0.98f));
        // Exactly 0.01 from 1: as floats, 1.01f - 1f and 1f - 0.99f fall a hair short of 0.01f.
        AssertAccepted(Pinch(1.01f));
        AssertAccepted(Pinch(0.99f));
        AssertRefused(Pinch(0.24f));
        AssertRefused(Pinch(4.01f));
        AssertRefused(Pinch(1f));
        AssertRefused(Pinch(1.005f));
        AssertRefused(Pinch(0.995f));
    }

    [Theory]
    [InlineData("click", null)]
    [InlineData("Tap", null)]
    [InlineData("", null)]
    [InlineData("global", "power")]
    [InlineData("global", "Back")]
    [InlineData("global", "allapps")]
    [InlineData("global", "")]
    [InlineData("key", "F5")]
    [InlineData("key", "enter")]
    [InlineData("key", "back")]
    public void AnUnknownKindGlobalOrKeyIsRefused(string kind, string? keyName)
    {
        var input = kind switch
        {
            "global" => Global(keyName!),
            "key" => Key(keyName!),
            _ => Input(kind) with { X = 0.5f, Y = 0.5f },
        };

        AssertRefused(input);
    }

    [Fact]
    public void MetaIsAThreeBitMask()
    {
        for (var meta = 0; meta <= 7; meta++)
        {
            Assert.Equal(meta, AssertAccepted(Key("ArrowLeft", meta)).Meta);
        }

        AssertRefused(Key("ArrowLeft", -1));
        AssertRefused(Key("ArrowLeft", 8));
        AssertRefused(Key("ArrowLeft", int.MaxValue));
    }

    [Fact]
    public void AWindowsPasteWithCrLfIsNormalised()
    {
        Assert.Equal("one\ntwo\n\tthree\n", AssertAccepted(Text("one\r\ntwo\r\n\tthree\n")).Text);

        // The cap applies to what is delivered, so a paste only over it because of CRLF still fits.
        var crlf = "a" + string.Concat(Enumerable.Repeat("\r\n", PhoneScreenInputValidation.MaxTextLength / 2));
        Assert.True(crlf.Length > PhoneScreenInputValidation.MaxTextLength);
        Assert.Equal(1 + (PhoneScreenInputValidation.MaxTextLength / 2), AssertAccepted(Text(crlf)).Text!.Length);
    }

    [Fact]
    public void TextOver4096OrWithALoneSurrogateIsRefused()
    {
        Assert.Equal(4096, PhoneScreenInputValidation.MaxTextLength);
        AssertAccepted(Text(new string('a', 4096)));
        AssertAccepted(Text("smile 😀 tab\tend"));

        AssertRefused(Text(new string('a', 4097)));
        AssertRefused(Text("a\uD83D"));
        AssertRefused(Text("\uD83Da"));
        AssertRefused(Text("\uDE00b"));
        AssertRefused(Text("a\u0001b"));
        AssertRefused(Text("a\u001Bb"));
        AssertRefused(Text("a\rb"));
        AssertRefused(Text("\0"));
    }

    [Fact]
    public void ALongPasteSplitsOnCharacterBoundaries()
    {
        const int max = PhoneScreenInputValidation.MaxTextLength;
        var emoji = "😀";

        var straddlingPair = new string('a', max - 1) + emoji + "tail";
        var pieces = PhoneScreenInputValidation.SplitText(straddlingPair);
        Assert.Equal(max - 1, pieces[0].Length);
        AssertWellSplit(straddlingPair, pieces);

        var straddlingCrLf = new string('a', max - 1) + "\r\nnext line";
        pieces = PhoneScreenInputValidation.SplitText(straddlingCrLf);
        Assert.False(pieces[0].EndsWith('\r'));
        AssertWellSplit(straddlingCrLf, pieces);

        var manyEmoji = string.Concat(Enumerable.Repeat(emoji, 10_000));
        AssertWellSplit(manyEmoji, PhoneScreenInputValidation.SplitText(manyEmoji));

        Assert.Single(PhoneScreenInputValidation.SplitText("short"));
        Assert.Empty(PhoneScreenInputValidation.SplitText(string.Empty));
    }

    public static TheoryData<string, string, int> WorstCaseTexts() => new()
    {
        // The phone drops an uplink frame over 16 KiB; 4096 units of emoji escape to about 24 KiB.
        { "emoji", string.Concat(Enumerable.Repeat("\U0001F600", PhoneScreenInputValidation.MaxTextLength / 2)), 2 },
        { "cjk", new string('一', PhoneScreenInputValidation.MaxTextLength), 1 },
        { "escaped", string.Concat(Enumerable.Repeat("\"\\\n<&+", 683))[..PhoneScreenInputValidation.MaxTextLength], 1 },
    };

    [Theory]
    [MemberData(nameof(WorstCaseTexts))]
    public void EveryPieceFitsOneUplinkFrame(string name, string text, int expectedPieces)
    {
        var pieces = PhoneScreenInputValidation.SplitText(text);

        Assert.Equal(expectedPieces, pieces.Count);
        AssertWellSplit(text, pieces);
        foreach (var piece in pieces)
        {
            var frame = MessageSerializer.Serialize(new RemexMessage
            {
                Type = MessageTypes.PhoneScreenInput,
                PhoneScreenInput = AssertAccepted(Text(piece)) with
                {
                    SessionId = new string('a', 64), Seq = long.MaxValue, StreamSerial = long.MaxValue,
                },
            });
            Assert.True(frame.Length <= 16 * 1024, $"a {name} piece is {frame.Length} bytes");
        }
    }

    [Fact]
    public void TextTooBigAsJsonIsRefusedWhole()
    {
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", PhoneScreenInputValidation.MaxTextLength / 2));

        AssertRefused(Text(emoji));
        AssertAccepted(Text(emoji[..2560]));
        AssertRefused(Text(emoji[..2562]));
    }

    private static void AssertWellSplit(string original, IReadOnlyList<string> pieces)
    {
        Assert.NotEmpty(pieces);
        Assert.Equal(original, string.Concat(pieces));
        foreach (var piece in pieces)
        {
            Assert.InRange(piece.Length, 1, PhoneScreenInputValidation.MaxTextLength);
            AssertAccepted(Text(piece));
        }
    }

    [Fact]
    public void TheEnvelopeFieldsAreChecked()
    {
        AssertRefused(null);
        AssertRefused(Tap() with { SessionId = string.Empty });
        AssertRefused(Tap() with { SessionId = "bad id" });
        AssertRefused(Tap() with { Seq = 0 });
        AssertRefused(Tap() with { Seq = -1 });
        AssertRefused(Tap() with { StreamSerial = -1 });

        AssertAccepted(Tap() with { Seq = long.MaxValue, StreamSerial = 0 });
    }
}

using FluentAssertions;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class PhoneKeyMapperTests
{
    [Theory]
    [InlineData(PhoneKey.Enter, PhoneScreenKeyNames.Enter, true, false, false, 1)]
    [InlineData(PhoneKey.Backspace, PhoneScreenKeyNames.Backspace, false, true, false, 2)]
    [InlineData(PhoneKey.Delete, PhoneScreenKeyNames.Delete, false, false, false, 0)]
    [InlineData(PhoneKey.Left, PhoneScreenKeyNames.ArrowLeft, false, false, true, 4)]
    [InlineData(PhoneKey.Right, PhoneScreenKeyNames.ArrowRight, true, true, false, 3)]
    [InlineData(PhoneKey.Up, PhoneScreenKeyNames.ArrowUp, true, false, true, 5)]
    [InlineData(PhoneKey.Down, PhoneScreenKeyNames.ArrowDown, false, true, true, 6)]
    [InlineData(PhoneKey.Tab, PhoneScreenKeyNames.Tab, true, true, true, 7)]
    public void NamedKeysCarryTheirMeta(PhoneKey key, string keyName, bool shift, bool ctrl, bool alt, int meta)
    {
        var result = new PhoneKeyMapper().KeyDown(key, shift, ctrl, alt);

        result.Action.Should().Be(PhoneKeyAction.Send);
        var input = PhoneInputAssert.Valid(result.Input);
        input.Kind.Should().Be(PhoneScreenInputKinds.Key);
        input.KeyName.Should().Be(keyName);
        input.Meta.Should().Be(meta);
    }

    [Fact]
    public void EscapeIsBack()
    {
        var result = new PhoneKeyMapper().KeyDown(PhoneKey.Escape, shift: false, ctrl: false, alt: false);

        result.Action.Should().Be(PhoneKeyAction.Send);
        var input = PhoneInputAssert.Valid(result.Input);
        input.Kind.Should().Be(PhoneScreenInputKinds.Global);
        input.KeyName.Should().Be(PhoneScreenGlobalKeys.Back);
    }

    [Theory]
    [InlineData(PhoneKey.Other, false, false, false)]
    [InlineData(PhoneKey.Other, true, false, false)]
    [InlineData(PhoneKey.Other, false, true, false)]
    [InlineData(PhoneKey.V, false, false, false)]
    [InlineData(PhoneKey.V, true, false, false)]
    [InlineData(PhoneKey.K, false, false, false)]
    [InlineData(PhoneKey.C, true, false, false)]
    [InlineData(PhoneKey.C, false, false, true)]
    public void PrintableKeysPassThrough(PhoneKey key, bool shift, bool ctrl, bool alt)
    {
        var result = new PhoneKeyMapper().KeyDown(key, shift, ctrl, alt);

        result.Should().Be(new PhoneKeyResult(PhoneKeyAction.PassThrough, null));
    }

    [Fact]
    public void CtrlKAndCtrlCAreSwallowed()
    {
        var mapper = new PhoneKeyMapper();

        mapper.KeyDown(PhoneKey.K, shift: false, ctrl: true, alt: false).Should().Be(new PhoneKeyResult(PhoneKeyAction.Swallow, null));
        mapper.KeyDown(PhoneKey.C, shift: false, ctrl: true, alt: false).Should().Be(new PhoneKeyResult(PhoneKeyAction.Swallow, null));
        mapper.KeyDown(PhoneKey.C, shift: true, ctrl: true, alt: false).Should().Be(new PhoneKeyResult(PhoneKeyAction.Swallow, null));
        mapper.KeyDown(PhoneKey.V, shift: false, ctrl: true, alt: false).Should().Be(new PhoneKeyResult(PhoneKeyAction.Paste, null));
    }

    [Fact]
    public void CtrlFOpensThePhoneSearchOncePerPress()
    {
        var mapper = new PhoneKeyMapper();
        var search = new PhoneKeyResult(PhoneKeyAction.Send,
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.AllApps));

        PhoneInputAssert.Valid(mapper.KeyDown(PhoneKey.F, shift: false, ctrl: true, alt: false).Input);
        mapper.Reset();
        mapper.KeyDown(PhoneKey.F, shift: false, ctrl: true, alt: false).Should().Be(search);
        mapper.KeyDown(PhoneKey.F, shift: false, ctrl: true, alt: false).Action.Should().Be(PhoneKeyAction.Swallow, "auto-repeat");
        mapper.KeyUp(PhoneKey.F);
        mapper.KeyDown(PhoneKey.F, shift: false, ctrl: true, alt: false).Should().Be(search);

        mapper.KeyDown(PhoneKey.F, shift: false, ctrl: false, alt: false).Action.Should().Be(PhoneKeyAction.PassThrough, "a plain f is text");
    }

    [Theory]
    [InlineData(PhoneKey.V)]
    [InlineData(PhoneKey.K)]
    [InlineData(PhoneKey.C)]
    [InlineData(PhoneKey.F)]
    public void AltGrLettersAreTextNotShortcuts(PhoneKey key)
    {
        // Windows reports AltGr as Ctrl+Alt; on a Polish layout AltGr+C is "ć".
        var result = new PhoneKeyMapper().KeyDown(key, shift: false, ctrl: true, alt: true);

        result.Should().Be(new PhoneKeyResult(PhoneKeyAction.PassThrough, null));
    }

    [Theory]
    [InlineData(PhoneKey.Enter, false)]
    [InlineData(PhoneKey.Tab, false)]
    [InlineData(PhoneKey.Escape, false)]
    [InlineData(PhoneKey.V, true)]
    public void HeldEnterTabEscapeSendOnce(PhoneKey key, bool ctrl)
    {
        var mapper = new PhoneKeyMapper();

        var first = mapper.KeyDown(key, shift: false, ctrl, alt: false);
        first.Action.Should().BeOneOf(PhoneKeyAction.Send, PhoneKeyAction.Paste);

        mapper.KeyDown(key, shift: false, ctrl, alt: false)
            .Should().Be(new PhoneKeyResult(PhoneKeyAction.Swallow, null), "a held key repeats, and a handled repeat still keeps Tab from moving focus");
        mapper.KeyDown(key, shift: false, ctrl, alt: false).Action.Should().Be(PhoneKeyAction.Swallow);

        mapper.KeyUp(key);
        mapper.KeyDown(key, shift: false, ctrl, alt: false).Action.Should().Be(first.Action);
    }

    [Theory]
    [InlineData(PhoneKey.Backspace)]
    [InlineData(PhoneKey.Delete)]
    [InlineData(PhoneKey.Left)]
    [InlineData(PhoneKey.Right)]
    [InlineData(PhoneKey.Up)]
    [InlineData(PhoneKey.Down)]
    public void HeldBackspaceAndArrowsRepeat(PhoneKey key)
    {
        var mapper = new PhoneKeyMapper();

        for (var i = 0; i < 3; i++)
            mapper.KeyDown(key, shift: false, ctrl: false, alt: false).Action.Should().Be(PhoneKeyAction.Send);
    }

    [Fact]
    public void ResetForgetsHeldKeys()
    {
        var mapper = new PhoneKeyMapper();
        mapper.KeyDown(PhoneKey.Enter, shift: false, ctrl: false, alt: false).Action.Should().Be(PhoneKeyAction.Send);
        mapper.KeyDown(PhoneKey.V, shift: false, ctrl: true, alt: false).Action.Should().Be(PhoneKeyAction.Paste);

        // Focus left the picture while both were down, so their KeyUp never arrived.
        mapper.Reset();

        mapper.KeyDown(PhoneKey.Enter, shift: false, ctrl: false, alt: false).Action.Should().Be(PhoneKeyAction.Send);
        mapper.KeyDown(PhoneKey.V, shift: false, ctrl: true, alt: false).Action.Should().Be(PhoneKeyAction.Paste);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\t")]
    [InlineData("\b")]
    [InlineData("\u0016")]
    [InlineData("\u007f")]
    [InlineData("\u001b")]
    public void ControlCharactersAreNotText(string? text)
    {
        new PhoneKeyMapper().Text(text).Should().BeEmpty();
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("ć", "ć")]
    [InlineData("नमस्ते", "नमस्ते")]
    [InlineData("😀", "😀")]
    [InlineData("a\u0001b", "ab")]
    public void PrintableTextIsText(string text, string expected)
    {
        var input = PhoneInputAssert.Valid(new PhoneKeyMapper().Text(text).Should().ContainSingle().Subject);

        input.Kind.Should().Be(PhoneScreenInputKinds.Text);
        input.Text.Should().Be(expected);
    }

    [Fact]
    public void AnEmojiTypedInTwoHalvesArrivesWhole()
    {
        var mapper = new PhoneKeyMapper();

        mapper.Text("\uD83D").Should().BeEmpty("the high half waits for its low half");
        var input = PhoneInputAssert.Valid(mapper.Text("\uDE00").Should().ContainSingle().Subject);
        input.Text.Should().Be("😀");

        mapper.Text("a\uD83D").Should().ContainSingle().Which.Text.Should().Be("a");
        mapper.Text("b").Should().ContainSingle().Which.Text.Should().Be("b", "a high half not followed by a low half is dropped");
        mapper.Text("\uDE00c").Should().ContainSingle().Which.Text.Should().Be("c", "a leading lone low half is dropped");

        mapper.Text("\uD83D").Should().BeEmpty();
        mapper.Reset();
        mapper.Text("\uDE00").Should().BeEmpty("focus left the picture between the halves");
    }

    [Fact]
    public void ALongCommitGoesInOrderedPieces()
    {
        var text = string.Concat(Enumerable.Repeat("नमस्ते😀", 1000));

        var pieces = new PhoneKeyMapper().Text(text);

        pieces.Should().HaveCountGreaterThan(1);
        pieces.Should().AllSatisfy(piece => PhoneInputAssert.Valid(piece));
        string.Concat(pieces.Select(p => p.Text)).Should().Be(text);
    }

    [Fact]
    public void F6LeavesThePicture()
    {
        var mapper = new PhoneKeyMapper();

        mapper.KeyDown(PhoneKey.F6, shift: false, ctrl: false, alt: false).Should().Be(new PhoneKeyResult(PhoneKeyAction.LeavePicture, null));
        mapper.KeyDown(PhoneKey.F6, shift: true, ctrl: false, alt: false).Action.Should().Be(PhoneKeyAction.LeavePicture);
    }

    [Fact]
    public void ALongPasteGoesInOrderedPieces()
    {
        var text = string.Concat(Enumerable.Range(0, 2000).Select(i => $"{i:D4}😀\r\n"));

        var pieces = PhoneKeyMapper.Paste(text, out var tooLong);

        tooLong.Should().BeFalse();
        pieces.Should().HaveCountGreaterThan(1);
        pieces.Should().AllSatisfy(piece =>
        {
            PhoneInputAssert.Valid(piece);
            piece.Kind.Should().Be(PhoneScreenInputKinds.Text);
        });
        string.Concat(pieces.Select(p => p.Text)).Should().Be(text.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void PasteOverTheCapSendsNothing()
    {
        PhoneKeyMapper.Paste(new string('a', 32_769), out var tooLong).Should().BeEmpty();
        tooLong.Should().BeTrue();

        PhoneKeyMapper.Paste(new string('a', 32_768), out tooLong).Should().HaveCount(8);
        tooLong.Should().BeFalse();

        PhoneKeyMapper.Paste(string.Concat(Enumerable.Repeat("a\r\n", 16_384)), out tooLong).Should().NotBeEmpty("the cap counts what is sent, after CRLF becomes LF");
        tooLong.Should().BeFalse();

        PhoneKeyMapper.Paste(null, out tooLong).Should().BeEmpty();
        tooLong.Should().BeFalse();
        PhoneKeyMapper.Paste(string.Empty, out tooLong).Should().BeEmpty();
        tooLong.Should().BeFalse();
    }

    [Fact]
    public void PasteNormalisesLineEndings()
    {
        var pieces = PhoneKeyMapper.Paste("one\r\ntwo\rthree\nfour\tfive\u0000\u000c", out _);

        PhoneInputAssert.Valid(pieces.Should().ContainSingle().Subject).Text.Should().Be("one\ntwo\nthree\nfour\tfive");
    }
}

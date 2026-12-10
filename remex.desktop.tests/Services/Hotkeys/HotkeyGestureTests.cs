using FluentAssertions;
using Remex.Desktop.Services.Hotkeys;

namespace Remex.Desktop.Tests.Services.Hotkeys;

public class HotkeyGestureTests
{
    [Fact]
    public void ParsesAndFormatsCtrlAltP()
    {
        HotkeyGesture.TryParse("Ctrl+Alt+P", out var gesture).Should().BeTrue();

        gesture.Modifiers.Should().Be(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt);
        gesture.Key.Should().Be("P");
        gesture.Format().Should().Be("Ctrl+Alt+P");

        gesture.TryToWin32(out var modifiers, out var virtualKey).Should().BeTrue();
        modifiers.Should().Be(0x0002u | 0x0001u, "MOD_CONTROL | MOD_ALT");
        virtualKey.Should().Be(0x50u, "VK for P");
    }

    [Theory]
    [InlineData("P")]
    [InlineData("Shift+P")]
    [InlineData("F5")]
    [InlineData("Shift+F5")]
    public void AKeyWithNoModifierIsRefused(string text)
    {
        HotkeyGesture.TryParse(text, out _).Should().BeFalse("a lone key or Shift alone would steal ordinary typing");
    }

    [Theory]
    [InlineData("alt+ctrl+p")]
    [InlineData("P+Alt+Ctrl")]
    [InlineData(" Ctrl + Alt + p ")]
    [InlineData("Control+Alt+P")]
    public void FormatIsCanonicalWhateverTheInputOrder(string text)
    {
        HotkeyGesture.TryParse(text, out var gesture).Should().BeTrue();

        gesture.Format().Should().Be("Ctrl+Alt+P");
    }

    [Fact]
    public void EveryModifierFormatsInCanonicalOrder()
    {
        HotkeyGesture.TryParse("Win+Shift+F24+Alt+Ctrl", out var gesture).Should().BeTrue();

        gesture.Format().Should().Be("Ctrl+Alt+Shift+Win+F24");
        gesture.TryToWin32(out var modifiers, out var virtualKey).Should().BeTrue();
        modifiers.Should().Be(0x2u | 0x1u | 0x4u | 0x8u);
        virtualKey.Should().Be(0x87u, "VK_F24");
    }

    [Theory]
    [InlineData("Ctrl+Alt+Space")]
    [InlineData("Ctrl+Alt+F25")]
    [InlineData("Ctrl+Alt+F0")]
    [InlineData("Ctrl+Alt+PP")]
    [InlineData("Ctrl+Alt+P+Q")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Hyper+P")]
    [InlineData("Ctrl++P")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownKeyIsRefused(string? text)
    {
        HotkeyGesture.TryParse(text, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Ctrl+0", 0x30u)]
    [InlineData("Win+9", 0x39u)]
    [InlineData("Alt+F1", 0x70u)]
    [InlineData("Ctrl+A", 0x41u)]
    public void DigitsLettersAndFunctionKeysMapToTheirVirtualKeys(string text, uint expected)
    {
        HotkeyGesture.TryParse(text, out var gesture).Should().BeTrue();

        gesture.TryToWin32(out _, out var virtualKey).Should().BeTrue();
        virtualKey.Should().Be(expected);
    }
}

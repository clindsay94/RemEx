using System.Runtime.Versioning;
using FluentAssertions;
using Remex.Desktop.Services.Hotkeys;

namespace Remex.Desktop.Tests.Services.Hotkeys;

/// <summary>
/// Real <c>RegisterHotKey</c> calls on an unlikely combination. Nothing here injects a key press: a
/// second registration failing is the only observable that needs no input.
/// </summary>
[SupportedOSPlatform("windows")]
public class WindowsGlobalHotkeyServiceTests
{
    private static HotkeyGesture Unlikely()
    {
        HotkeyGesture.TryParse("Ctrl+Alt+Shift+Win+F24", out var gesture).Should().BeTrue();
        return gesture;
    }

    [WindowsOnlyFact("RegisterHotKey")]
    public void ASecondOwnerOfTheSameCombinationIsToldItIsInUse()
    {
        using var first = new WindowsGlobalHotkeyService();
        using var second = new WindowsGlobalHotkeyService();

        first.Apply(Unlikely()).Should().Be(HotkeyRegistration.Registered);
        second.Apply(Unlikely()).Should().Be(HotkeyRegistration.InUseByAnotherApp);
        second.Status.Should().Be(HotkeyRegistration.InUseByAnotherApp);
        first.Status.Should().Be(HotkeyRegistration.Registered);
    }

    [WindowsOnlyFact("RegisterHotKey")]
    public void ApplyNullUnregisters()
    {
        using var first = new WindowsGlobalHotkeyService();
        using var second = new WindowsGlobalHotkeyService();

        first.Apply(Unlikely()).Should().Be(HotkeyRegistration.Registered);
        first.Apply(null).Should().Be(HotkeyRegistration.Disabled);
        first.Status.Should().Be(HotkeyRegistration.Disabled);

        second.Apply(Unlikely()).Should().Be(HotkeyRegistration.Registered, "the first owner let the combination go");
    }

    [WindowsOnlyFact("RegisterHotKey")]
    public void DisposeReleasesTheCombination()
    {
        var first = new WindowsGlobalHotkeyService();
        first.Apply(Unlikely()).Should().Be(HotkeyRegistration.Registered);
        first.Dispose();

        using var second = new WindowsGlobalHotkeyService();
        second.Apply(Unlikely()).Should().Be(HotkeyRegistration.Registered);
    }
}

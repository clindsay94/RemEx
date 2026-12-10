using FluentAssertions;
using Remex.Desktop.Services.Hotkeys;

namespace Remex.Desktop.Tests.Services.Hotkeys;

public class UnavailableGlobalHotkeyServiceTests
{
    [Fact]
    public void ReportsNotAvailable()
    {
        using var service = new UnavailableGlobalHotkeyService();
        HotkeyGesture.TryParse("Ctrl+Alt+P", out var gesture).Should().BeTrue();

        service.IsAvailable.Should().BeFalse();
        service.Apply(gesture).Should().Be(HotkeyRegistration.NotAvailable);
        service.Apply(null).Should().Be(HotkeyRegistration.NotAvailable);
        service.Status.Should().Be(HotkeyRegistration.NotAvailable);
    }
}

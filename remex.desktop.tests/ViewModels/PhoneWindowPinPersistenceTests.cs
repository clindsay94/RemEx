using Avalonia;
using FluentAssertions;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.Tests.Fakes;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// "Keep on top" is saved for a phone even before the window has ever been moved, so it survives the phone dropping
/// off and coming back, and a restart (RemEx-ctcxv.12).
/// </summary>
public sealed class PhoneWindowPinPersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remex-phone-window-pin-" + Guid.NewGuid().ToString("N"));
    private readonly FakePhoneScreenService _service = new();

    public PhoneWindowPinPersistenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<PhoneWindowViewModel> CreateAsync()
    {
        var vm = new PhoneWindowViewModel(() => _service, new PhoneWindowStore(Path.Combine(_dir, "phone_window.json")), new ManualTimeProvider(), new FakeHostClipboard())
        {
            PostToUi = work => work(),
        };
        await vm.LoadAsync();
        return vm;
    }

    [Fact]
    public async Task APinWithNoSavedBounds_SurvivesAReconnectAndARestart()
    {
        var vm = await CreateAsync();
        var phone = vm.SelectedPhone;
        phone.Should().NotBeNull();
        vm.SavedBounds.Should().BeNull("the test is blind unless the window has never been placed");

        vm.IsPinned = true;
        await vm.PendingSave;

        var gone = _service.Phones.ToList();
        _service.Phones.Clear();
        vm.RefreshPhones();
        vm.SelectedPhone.Should().BeNull();
        _service.Phones.AddRange(gone);
        vm.RefreshPhones();

        vm.SelectedPhone.Should().Be(phone);
        vm.IsPinned.Should().BeTrue();
        (await CreateAsync()).IsPinned.Should().BeTrue();
    }

    [Fact]
    public async Task ThePlaceholderBounds_StillOpenTheWindowAtTheDefaultSpot_Pinned()
    {
        var vm = await CreateAsync();
        vm.IsPinned = true;
        await vm.PendingSave;

        var primary = new PixelRect(0, 0, 1920, 1040);
        var placed = PhoneWindowPlacement.Resolve(vm.SavedBounds, [primary], primary, 1.0, 9.0 / 19.5);

        placed.Should().Be(PhoneWindowPlacement.Resolve(null, [primary], primary, 1.0, 9.0 / 19.5) with { IsPinned = true });
    }
}

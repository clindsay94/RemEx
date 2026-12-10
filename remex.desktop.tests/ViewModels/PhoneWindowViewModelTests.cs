using FluentAssertions;
using Remex.Core.Models;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Desktop.Tests.Fakes;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Tests.ViewModels;

public sealed class PhoneWindowViewModelTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;
    private readonly FakePhoneScreenService _service = new();
    private readonly ManualTimeProvider _time = new();

    public PhoneWindowViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "remex-phone-window-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "phone_window.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<PhoneWindowViewModel> CreateAsync(Func<IPhoneScreenService?>? resolve = null)
    {
        var vm = new PhoneWindowViewModel(resolve ?? (() => _service), new PhoneWindowStore(_path), _time)
        {
            PostToUi = work => work(),
        };
        await vm.LoadAsync();
        return vm;
    }

    private async Task<PhoneWindowViewModel> LiveAsync()
    {
        var vm = await CreateAsync();
        await vm.ShowMyPhoneCommand.ExecuteAsync(null);
        _service.SetPhase(PhoneScreenPhase.Live);
        vm.State.Should().Be(PhoneWindowState.Live);
        return vm;
    }

    private static DesktopViewer Viewer(string clientId) =>
        new(clientId, clientId, DesktopCaptureMode.VirtualDesktop, []);

    [Fact]
    public async Task EachPhaseMapsToItsState()
    {
        var vm = await CreateAsync();
        vm.State.Should().Be(PhoneWindowState.Ready);
        vm.StateKey.Should().Be(PhoneEndReasonText.ReadyKey);

        _service.SetPhase(PhoneScreenPhase.Requesting);
        vm.State.Should().Be(PhoneWindowState.Waiting);
        vm.StateKey.Should().Be("PhoneWindow_Waiting");

        _service.SetPhase(PhoneScreenPhase.WaitingForPhone);
        vm.State.Should().Be(PhoneWindowState.Waiting);

        _service.SetPhase(PhoneScreenPhase.Live);
        vm.State.Should().Be(PhoneWindowState.Live);
        vm.StateKey.Should().Be("PhoneWindow_LiveName");

        _service.SetPhase(PhoneScreenPhase.Ended, endReason: "declined");
        vm.State.Should().Be(PhoneWindowState.Ended);
        vm.StateKey.Should().Be(PhoneEndReasonText.DeclinedKey);

        _service.SetPhase(PhoneScreenPhase.Ended, endReason: "closed");
        vm.State.Should().Be(PhoneWindowState.Ready, "an ending the PC asked for shows no message");

        _service.DecoderAvailable = false;
        _service.SetPhase(PhoneScreenPhase.Idle);
        vm.State.Should().Be(PhoneWindowState.DecoderMissing);
        vm.StateKey.Should().Be(PhoneEndReasonText.FfmpegMissingKey);

        _service.Phones.Clear();
        _service.DecoderAvailable = true;
        _service.SetPhase(PhoneScreenPhase.Idle);
        vm.RefreshPhones();
        vm.State.Should().Be(PhoneWindowState.NoPhone);
        vm.StateKey.Should().Be("PhoneWindow_NoPhone");
    }

    [Fact]
    public async Task NoServiceMeansNoPhoneAndNothingThrows()
    {
        IPhoneScreenService? resolved = null;
        var vm = await CreateAsync(() => resolved);

        vm.State.Should().Be(PhoneWindowState.NoPhone);
        await vm.ShowMyPhoneCommand.ExecuteAsync(null);
        vm.SetAttention(focused: false, hovered: false, hidden: true);
        vm.OnDesktopViewersChanged([Viewer("phone-a")]);
        vm.AcceptOffer(new PhoneScreenOffer(FakePhoneScreenService.PhoneA, "offer-1"));
        await vm.CloseAsync();
        vm.State.Should().Be(PhoneWindowState.NoPhone);

        resolved = _service;
        vm.RefreshPhones();
        vm.State.Should().Be(PhoneWindowState.Ready, "the service is resolved again on every use");
    }

    [Fact]
    public async Task ClosingStopsTheSession()
    {
        var vm = await LiveAsync();

        await vm.CloseAsync();

        _service.Stops.Should().Equal("closed");
        _service.RaiseFrame(1);
        vm.Frames.TryTake(out _).Should().BeFalse();
    }

    [Fact]
    public async Task StopAsksForClosed()
    {
        var vm = await LiveAsync();

        await vm.StopCommand.ExecuteAsync(null);

        _service.Stops.Should().Equal("closed");
        vm.State.Should().Be(PhoneWindowState.Ready);
    }

    [Fact]
    public async Task GlanceTunesDownAndFocusRestoresWithAKeyframe()
    {
        var vm = await LiveAsync();
        var preset = PhoneWindowPresets.For(PhoneWindowPresets.Balanced);

        vm.SetAttention(focused: false, hovered: false, hidden: false);
        _service.Tunes.Should().BeEmpty();

        _time.Advance(TimeSpan.FromSeconds(5));
        _service.Tunes.Should().Equal((PhoneGlancePolicy.GlanceFps, preset.BitrateKbps / 4));

        vm.SetAttention(focused: true, hovered: false, hidden: false);
        _service.Tunes.Last().Should().Be((preset.Fps, preset.BitrateKbps));
        _service.KeyframeRequests.Should().Be(1);
    }

    [Fact]
    public async Task HiddenForFiveMinutesStopsIdle()
    {
        var vm = await LiveAsync();

        vm.SetAttention(focused: false, hovered: false, hidden: true);
        _time.Advance(TimeSpan.FromMinutes(5));

        _service.Stops.Should().Equal("idle");
        vm.State.Should().Be(PhoneWindowState.Ended);
        vm.StateKey.Should().Be(PhoneEndReasonText.IdleKey);
    }

    [Fact]
    public async Task AnOfferRequestsWithItsOfferId()
    {
        _service.Phones.Add(FakePhoneScreenService.PhoneB);
        var vm = await CreateAsync();

        vm.AcceptOffer(new PhoneScreenOffer(FakePhoneScreenService.PhoneB, "offer-7"));

        _service.Requests.Should().ContainSingle();
        _service.Requests[0].ClientId.Should().Be("phone-b");
        _service.Requests[0].OfferId.Should().Be("offer-7");
        vm.SelectedPhone.Should().Be(FakePhoneScreenService.PhoneB);
    }

    [Fact]
    public async Task AnOfferFromAnotherPhoneWhileLiveIsIgnored()
    {
        _service.Phones.Add(FakePhoneScreenService.PhoneB);
        var vm = await LiveAsync();

        vm.AcceptOffer(new PhoneScreenOffer(FakePhoneScreenService.PhoneB, "offer-8"));

        _service.Requests.Should().ContainSingle("only the original request went out");
        vm.State.Should().Be(PhoneWindowState.Live);
    }

    [Fact]
    public async Task ARequestThatThrowsShowsDisconnected()
    {
        var vm = await CreateAsync();
        _service.RequestFailure = new InvalidOperationException("socket gone");

        await vm.ShowMyPhoneCommand.ExecuteAsync(null);

        vm.State.Should().Be(PhoneWindowState.Ended);
        vm.StateKey.Should().Be(PhoneEndReasonText.DisconnectedKey);
    }

    [Fact]
    public async Task TheLoopNoticeShowsOnlyForTheSessionPhone()
    {
        var vm = await LiveAsync();

        vm.OnDesktopViewersChanged([Viewer("phone-b")]);
        vm.IsMirrorLoop.Should().BeFalse();

        vm.OnDesktopViewersChanged([Viewer("phone-b"), Viewer("phone-a")]);
        vm.IsMirrorLoop.Should().BeTrue();
        _service.RaiseFrame(1);
        vm.Frames.TryTake(out _).Should().BeFalse("the window shows the notice, not the hall of mirrors");

        vm.OnDesktopViewersChanged([]);
        vm.IsMirrorLoop.Should().BeFalse();
    }

    [Fact]
    public async Task FramesAfterTheSessionEndedAreIgnored()
    {
        var vm = await LiveAsync();

        _service.RaiseFrame(7);
        vm.Frames.TryTake(out var frame).Should().BeTrue();
        frame.Pixels[0].Should().Be(7);

        _service.SetPhase(PhoneScreenPhase.Ended, endReason: "user");
        _service.RaiseFrame(8);

        vm.Frames.TryTake(out _).Should().BeFalse();
    }

    [Fact]
    public async Task FramesBeforeLiveAreIgnored()
    {
        var vm = await CreateAsync();
        await vm.ShowMyPhoneCommand.ExecuteAsync(null);

        _service.RaiseFrame(3);

        vm.Frames.TryTake(out _).Should().BeFalse();
    }

    [Fact]
    public async Task PinAndBoundsAreSavedForThatPhone()
    {
        _service.Phones.Add(FakePhoneScreenService.PhoneB);
        var vm = await CreateAsync();
        vm.SelectedPhone = FakePhoneScreenService.PhoneB;

        vm.RememberBounds(new PhoneWindowBounds(100, 200, 360, 780, IsPinned: false));
        vm.IsPinned = true;
        await vm.PendingSave;

        var saved = await new PhoneWindowStore(_path).LoadAsync();
        saved.Phones.Should().ContainKey("phone-b").WhoseValue.Should().Be(new PhoneWindowBounds(100, 200, 360, 780, true));
        saved.Phones.Should().NotContainKey("phone-a");

        var reopened = await CreateAsync();
        reopened.SelectedPhone = FakePhoneScreenService.PhoneB;
        reopened.IsPinned.Should().BeTrue();
        reopened.SavedBounds.Should().Be(new PhoneWindowBounds(100, 200, 360, 780, true));
        reopened.SelectedPhone = FakePhoneScreenService.PhoneA;
        reopened.IsPinned.Should().BeFalse();
    }

    [Fact]
    public async Task PresetChangeWhileLiveTunes()
    {
        var vm = await LiveAsync();
        _service.Requests[0].Preset.Should().Be(PhoneWindowPresets.For(PhoneWindowPresets.Balanced));

        vm.SelectedPreset = PhoneWindowPresets.Sharp;

        var sharp = PhoneWindowPresets.For(PhoneWindowPresets.Sharp);
        _service.Tunes.Should().Equal((sharp.Fps, sharp.BitrateKbps));
        _service.Requests.Should().ContainSingle("sharpness applies the next time, so nothing is re-requested");
        await vm.PendingSave;
        (await new PhoneWindowStore(_path).LoadAsync()).Preset.Should().Be(PhoneWindowPresets.Sharp);
    }

    [Fact]
    public async Task APresetChangeWhileInGlanceStaysInGlance()
    {
        var vm = await LiveAsync();
        vm.SetAttention(focused: false, hovered: false, hidden: true);
        _service.Tunes.Clear();

        vm.SelectedPreset = PhoneWindowPresets.Sharp;

        var sharp = PhoneWindowPresets.For(PhoneWindowPresets.Sharp);
        _service.Tunes.Should().Equal((PhoneGlancePolicy.GlanceFps, sharp.BitrateKbps / 4));
    }

    [Fact]
    public async Task TheLastUsedPhoneIsSelectedNextTime()
    {
        _service.Phones.Add(FakePhoneScreenService.PhoneB);
        var vm = await CreateAsync();
        vm.SelectedPhone = FakePhoneScreenService.PhoneB;
        await vm.ShowMyPhoneCommand.ExecuteAsync(null);
        await vm.PendingSave;

        var reopened = await CreateAsync();

        reopened.SelectedPhone.Should().Be(FakePhoneScreenService.PhoneB);
        reopened.ShowPhonePicker.Should().BeTrue();
    }

    [Fact]
    public async Task DisposeUnsubscribes()
    {
        var vm = await CreateAsync();
        _service.StateChangedSubscribers.Should().Be(1);

        vm.Dispose();

        _service.StateChangedSubscribers.Should().Be(0);
    }
}

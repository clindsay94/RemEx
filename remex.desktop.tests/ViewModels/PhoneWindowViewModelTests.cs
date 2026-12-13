using FluentAssertions;
using Remex.Core.Messages.PhoneScreen;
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
    private readonly FakeHostClipboard _clipboard = new();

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
        var vm = new PhoneWindowViewModel(resolve ?? (() => _service), new PhoneWindowStore(_path), _time, _clipboard)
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
    public async Task MouseButtonChoicesAreSavedAndReset()
    {
        var vm = await CreateAsync();
        vm.RightButtonActionIndex.Should().Be((int)PhoneMouseAction.LongPress);
        vm.MiddleButtonActionIndex.Should().Be((int)PhoneMouseAction.Home);
        vm.BackButtonActionIndex.Should().Be((int)PhoneMouseAction.Back);
        vm.ForwardButtonActionIndex.Should().Be((int)PhoneMouseAction.Recents);

        vm.RightButtonActionIndex = (int)PhoneMouseAction.Search;
        vm.ForwardButtonActionIndex = (int)PhoneMouseAction.Nothing;
        vm.MiddleButtonActionIndex = -1; // a ComboBox with nothing selected
        await vm.PendingSave;

        vm.MouseButtons.Should().Be(new PhoneMouseButtons { Right = PhoneMouseAction.Search, XButton2 = PhoneMouseAction.Nothing });
        (await new PhoneWindowStore(_path).LoadAsync()).MouseButtons.Should().Be(vm.MouseButtons);
        var reopened = await CreateAsync();
        reopened.RightButtonActionIndex.Should().Be((int)PhoneMouseAction.Search);
        reopened.ForwardButtonActionIndex.Should().Be((int)PhoneMouseAction.Nothing);

        var changed = new List<string?>();
        reopened.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        reopened.ResetMouseButtonsCommand.Execute(null);
        await reopened.PendingSave;

        reopened.MouseButtons.Should().Be(new PhoneMouseButtons());
        changed.Should().Contain(nameof(PhoneWindowViewModel.RightButtonActionIndex), "the open flyout follows the reset");
        (await new PhoneWindowStore(_path).LoadAsync()).MouseButtons.Should().Be(new PhoneMouseButtons());
    }

    [Fact]
    public async Task ScreenOnlyIsRemembered()
    {
        var vm = await CreateAsync();
        vm.ShowChrome.Should().BeTrue();

        vm.EnterScreenOnlyCommand.Execute(null);
        await vm.PendingSave;

        vm.IsScreenOnly.Should().BeTrue();
        vm.ShowChrome.Should().BeFalse();
        var reopened = await CreateAsync();
        reopened.IsScreenOnly.Should().BeTrue();

        reopened.ShowControlsCommand.Execute(null);
        await reopened.PendingSave;
        (await new PhoneWindowStore(_path).LoadAsync()).ScreenOnly.Should().BeFalse();
    }

    [Fact]
    public async Task TheNavigationButtonsNeedControl()
    {
        var vm = await LiveAsync();
        var commands = new[] { vm.BackCommand, vm.HomeCommand, vm.RecentsCommand };
        commands.Should().OnlyContain(c => !c.CanExecute(null));

        _service.SetControl(control: true);
        _service.RaiseFrame(108, 240);
        commands.Should().OnlyContain(c => c.CanExecute(null));

        vm.IsControlPaused = true;
        commands.Should().OnlyContain(c => !c.CanExecute(null), "paused is not control");
    }

    [Fact]
    public async Task DisposeUnsubscribes()
    {
        var vm = await CreateAsync();
        _service.StateChangedSubscribers.Should().Be(1);

        vm.Dispose();

        _service.StateChangedSubscribers.Should().Be(0);
    }

    private static readonly PhoneScreenInput Tap = new(PhoneScreenInputKinds.Tap, 0.5f, 0.5f);
    private static readonly PhoneScreenInput Enter = new(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Enter);
    private static readonly PhoneScreenInput Hello = new(PhoneScreenInputKinds.Text, Text: "hello");

    /// <summary>Live, the phone granted control and typing, and a picture of the meta's shape is on screen.</summary>
    private async Task<PhoneWindowViewModel> ControlledAsync()
    {
        var vm = await LiveAsync();
        _service.SetControl(control: true);
        _service.RaiseFrame(108, 240);
        vm.ControlState.Should().Be(PhoneControlState.Active);
        return vm;
    }

    [Fact]
    public async Task ControlIsOfferedOnlyWhenThePhoneGrantedIt()
    {
        var vm = await LiveAsync();
        _service.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.NotRequested);

        vm.ControlState.Should().Be(PhoneControlState.Hidden);
        vm.ShowControlRow.Should().BeFalse();
        vm.ShowControlButtons.Should().BeFalse();
        vm.ShowControlToggle.Should().BeFalse();

        _service.SetControl(control: true);

        vm.ControlState.Should().Be(PhoneControlState.Active);
        vm.ShowControlRow.Should().BeTrue();
        vm.ShowControlButtons.Should().BeTrue();
        vm.ShowControlToggle.Should().BeTrue();
        vm.ShowControlLine.Should().BeFalse();

        var idleService = new FakePhoneScreenService();
        var idle = await CreateAsync(() => idleService);
        idle.ControlState.Should().Be(PhoneControlState.Hidden, "nothing is live");
        idle.ShowControlRow.Should().BeFalse();
    }

    [Fact]
    public async Task NothingIsSentBeforeThePhoneGrantedControl()
    {
        var vm = await LiveAsync();
        _service.RaiseFrame(108, 240);

        vm.TrySend(Tap).Should().BeFalse();
        vm.BackCommand.Execute(null);
        vm.HomeCommand.Execute(null);
        vm.TrySend(Enter).Should().BeFalse();
        _service.Inputs.Should().BeEmpty("the PC sends no input until the phone said control: true");

        _service.SetControl(control: true);
        vm.TrySend(Tap).Should().BeTrue();
        vm.BackCommand.Execute(null);
        vm.HomeCommand.Execute(null);
        vm.RecentsCommand.Execute(null);
        vm.NotificationsCommand.Execute(null);

        _service.Inputs.Should().Equal(
            Tap,
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Back),
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Home),
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Recents),
            new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Notifications));
    }

    [Fact]
    public async Task ASingleAppShareSaysWhy()
    {
        var vm = await LiveAsync();

        _service.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.AppScope);

        vm.ControlState.Should().Be(PhoneControlState.SingleApp);
        vm.ShowControlRow.Should().BeTrue();
        vm.ShowControlButtons.Should().BeFalse();
        vm.ShowControlToggle.Should().BeFalse();
        vm.ShowControlLine.Should().BeTrue();
        vm.ControlLineText.Should().Be(LocalizationService.Instance["PhoneWindow_ControlSingleApp"]);

        _service.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);
        vm.ControlState.Should().Be(PhoneControlState.NotEnabledOnPhone);
        vm.ControlLineText.Should().Be(LocalizationService.Instance["PhoneWindow_ControlNotEnabled"]);
        vm.TrySend(Tap).Should().BeFalse();
        _service.Inputs.Should().BeEmpty();
    }

    [Fact]
    public async Task PausingStopsEveryInputAndIsRememberedForThatPhone()
    {
        _service.Phones.Add(FakePhoneScreenService.PhoneB);
        var vm = await ControlledAsync();

        vm.IsControlPaused = true;

        vm.ControlState.Should().Be(PhoneControlState.Paused);
        vm.IsControlOn.Should().BeFalse();
        vm.ShowControlButtons.Should().BeFalse();
        vm.ShowControlToggle.Should().BeTrue("the person needs the switch to turn it back on");
        vm.ControlLineText.Should().Be(LocalizationService.Instance["PhoneWindow_ControlPaused"]);
        vm.TrySend(Tap).Should().BeFalse();
        vm.TrySend(Hello).Should().BeFalse();
        vm.BackCommand.Execute(null);
        _clipboard.Contents = "paste";
        await vm.PasteAsync();
        _service.Inputs.Should().BeEmpty();

        await vm.PendingSave;
        (await new PhoneWindowStore(_path).LoadAsync()).ControlPausedPhones.Should().Equal("phone-a");

        var reopened = await CreateAsync();
        await reopened.ShowMyPhoneCommand.ExecuteAsync(null);
        _service.SetPhase(PhoneScreenPhase.Live);
        _service.SetControl(control: true);
        reopened.ControlState.Should().Be(PhoneControlState.Paused, "a pause is remembered for that phone");

        reopened.IsControlOn = true;
        reopened.ControlState.Should().Be(PhoneControlState.Active);
        await reopened.PendingSave;
        (await new PhoneWindowStore(_path).LoadAsync()).ControlPausedPhones.Should().BeEmpty();

        vm.Dispose();
        reopened.Dispose();
        var other = await CreateAsync();
        other.SelectedPhone = FakePhoneScreenService.PhoneB;
        await other.ShowMyPhoneCommand.ExecuteAsync(null);
        _service.SetPhase(PhoneScreenPhase.Live, clientId: "phone-b");
        _service.SetControl(control: true);
        other.IsControlPaused = true;
        await other.PendingSave;
        (await new PhoneWindowStore(_path).LoadAsync()).ControlPausedPhones.Should().Equal("phone-b");
    }

    [Fact]
    public async Task TypingNeedsTheTypingCapability()
    {
        var vm = await LiveAsync();
        _service.RaiseFrame(108, 240);
        _service.SetControl(control: true, typing: false);
        _clipboard.Contents = "paste";

        vm.TrySend(Enter).Should().BeFalse();
        vm.TrySend(Hello).Should().BeFalse();
        await vm.PasteAsync();
        vm.TrySend(Tap).Should().BeTrue("pointer input needs control only");
        _service.Inputs.Should().Equal(Tap);

        _service.SetControl(control: true, typing: true);
        vm.TrySend(Enter).Should().BeTrue();
        vm.TrySend(Hello).Should().BeTrue();
        _service.Inputs.Should().Equal(Tap, Enter, Hello);
    }

    [Fact]
    public async Task PasteSendsTheClipboardText()
    {
        var vm = await ControlledAsync();
        _clipboard.Contents = "line one\r\nline two";

        await vm.PasteAsync();

        _service.Inputs.Should().Equal(new PhoneScreenInput(PhoneScreenInputKinds.Text, Text: "line one\nline two"));

        _service.Inputs.Clear();
        _clipboard.Contents = new string('x', 9000);
        await vm.PasteAsync();
        _service.Inputs.Select(i => i.Text!.Length).Should().Equal(4096, 4096, 808);

        _service.Inputs.Clear();
        _clipboard.Contents = null;
        await vm.PasteAsync();
        _service.Inputs.Should().BeEmpty("a clipboard that could not be read sends nothing");
    }

    [Fact]
    public async Task AnOversizedPasteSaysSoAndSendsNothing()
    {
        var vm = await ControlledAsync();
        _clipboard.Contents = new string('x', PhoneKeyMapper.MaxPasteLength + 1);

        await vm.PasteAsync();

        _service.Inputs.Should().BeEmpty();
        vm.ControlState.Should().Be(PhoneControlState.Active);
        vm.ShowControlLine.Should().BeTrue();
        vm.ControlLineText.Should().Be(LocalizationService.Instance["PhoneWindow_PasteTooLong"]);

        vm.TrySend(Tap).Should().BeTrue();
        vm.ShowControlLine.Should().BeFalse("the next input clears the notice");
    }

    [Fact]
    public async Task ControlFollowsAMidSessionChange()
    {
        var vm = await ControlledAsync();
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        _service.SetControl(control: false, blockedReason: PhoneScreenControlBlockedReasons.Off);

        vm.ControlState.Should().Be(PhoneControlState.NotEnabledOnPhone);
        changes.Should().Contain(nameof(PhoneWindowViewModel.ControlState)).And.Contain(nameof(PhoneWindowViewModel.ShowControlButtons));
        vm.TrySend(Tap).Should().BeFalse();

        _service.SetControl(control: true);

        vm.ControlState.Should().Be(PhoneControlState.Active);
        vm.TrySend(Tap).Should().BeTrue();
        _service.Inputs.Should().Equal(Tap);
    }

    [Fact]
    public async Task InputIsDroppedWhileThePictureAndMetaDisagree()
    {
        var vm = await LiveAsync();
        _service.SetControl(control: true);

        vm.TrySend(Tap).Should().BeFalse("no picture is on screen yet");

        _service.RaiseFrame(108, 240);
        vm.TrySend(Tap).Should().BeTrue();

        // The phone rotated: the meta is landscape, the picture on screen is still portrait.
        _service.Publish(_service.State with { Width = 2400, Height = 1080 });
        vm.TrySend(Tap).Should().BeFalse();
        vm.TrySend(new PhoneScreenInput(PhoneScreenInputKinds.Swipe, 0.1f, 0.1f, 0.9f, 0.9f, 300)).Should().BeFalse();
        vm.BackCommand.Execute(null);
        vm.TrySend(Enter).Should().BeTrue("keys do not point at the picture");

        _service.RaiseFrame(240, 108);
        vm.TrySend(Tap).Should().BeTrue();

        _service.Inputs.Select(i => i.Kind).Should().Equal(
            PhoneScreenInputKinds.Tap, PhoneScreenInputKinds.Global, PhoneScreenInputKinds.Key, PhoneScreenInputKinds.Tap);
    }

    [Fact]
    public async Task ATapMappedOnAStalePaintedPictureIsDropped()
    {
        var vm = await ControlledAsync();

        // The newest frame already has the meta's shape, but the one painted (and mapped against) does not yet.
        vm.TrySend(Tap, paintedPicture: (240, 108)).Should().BeFalse();
        vm.TrySend(Tap, paintedPicture: (108, 240)).Should().BeTrue();
        vm.TrySend(new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Back), paintedPicture: (240, 108))
            .Should().BeTrue("a global action points at nothing");
        _service.Inputs.Select(i => i.Kind).Should().Equal(PhoneScreenInputKinds.Tap, PhoneScreenInputKinds.Global);
    }

    [Fact]
    public async Task OnlyATouchCancelGetsPastAPauseOrAStalePicture()
    {
        var vm = await ControlledAsync();
        var cancel = new PhoneScreenInput(PhoneScreenInputKinds.Touch, 0.5f, 0.5f, Phase: PhoneScreenTouchPhases.Cancel);
        var touch = (string phase) => new PhoneScreenInput(PhoneScreenInputKinds.Touch, 0.5f, 0.5f, Phase: phase);

        vm.TrySend(touch(PhoneScreenTouchPhases.Down)).Should().BeTrue();
        vm.TrySend(touch(PhoneScreenTouchPhases.Down), paintedPicture: (240, 108)).Should().BeFalse();
        vm.TrySend(cancel, paintedPicture: (240, 108)).Should().BeTrue("a lift points at nothing the phone acts on");

        vm.IsControlPaused = true;
        vm.TrySend(touch(PhoneScreenTouchPhases.Down)).Should().BeFalse();
        vm.TrySend(touch(PhoneScreenTouchPhases.Move)).Should().BeFalse();
        vm.TrySend(touch(PhoneScreenTouchPhases.Up)).Should().BeFalse();
        vm.TrySend(cancel).Should().BeTrue("pausing must not leave a finger down on the phone");

        _service.SetPhase(PhoneScreenPhase.Ended, endReason: "user");
        vm.TrySend(cancel).Should().BeFalse("no session, nothing to lift");

        _service.Inputs.Select(i => i.Phase).Should().Equal(
            PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Cancel, PhoneScreenTouchPhases.Cancel);
    }

    [Fact]
    public async Task ANewSessionDoesNotInheritTheOldPicture()
    {
        var vm = await ControlledAsync();
        vm.TrySend(Tap).Should().BeTrue();

        // Every new session passes through a phase that is not live, and that drops the old picture.
        _service.SetPhase(PhoneScreenPhase.Ended, endReason: "stopped");
        _service.SetPhase(PhoneScreenPhase.Live);
        _service.SetControl(control: true);
        vm.ControlState.Should().Be(PhoneControlState.Active);
        vm.TrySend(Tap).Should().BeFalse("the old session's picture says nothing about the new one");

        _service.RaiseFrame(108, 240);
        vm.TrySend(Tap).Should().BeTrue();
        _service.Inputs.Should().HaveCount(2);
    }

    [Fact]
    public async Task NothingIsSentAfterTheSessionEnded()
    {
        var vm = await ControlledAsync();
        _clipboard.Contents = "late";

        _service.SetPhase(PhoneScreenPhase.Ended, endReason: "user");

        vm.ControlState.Should().Be(PhoneControlState.Hidden);
        vm.ShowControlRow.Should().BeFalse();
        vm.TrySend(Tap).Should().BeFalse();
        vm.TrySend(Hello).Should().BeFalse();
        vm.BackCommand.Execute(null);
        await vm.PasteAsync();
        _service.Inputs.Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusalFromTheHostIsReported()
    {
        var vm = await ControlledAsync();
        _service.InputResult = PhoneScreenInputResult.Throttled;

        vm.TrySend(Tap).Should().BeFalse();
        _service.Inputs.Should().Equal(Tap);
    }
}

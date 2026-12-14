using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// The Settings pairing card says when wrong PINs have paused pairing from a phone, and for how long
/// (RemEx-ctcxv.27, RemEx-ctcxv.26).
/// </summary>
public class PairingBlockNoticeTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private DateTimeOffset _now = Start;
    private Action? _posted;

    private ConnectionViewModel NewViewModel() => new()
    {
        PairingClock = () => _now,
        PairingDispatch = work => _posted += work,
    };

    private (ConnectionViewModel Vm, FakePairingService Service) Attached(DateTimeOffset? blockedUntil, bool active = false)
    {
        var service = new FakePairingService(active: active) { PhonePairingBlockedUntil = blockedUntil };
        var vm = NewViewModel();
        vm.AttachEmbeddedPairingService(service);
        return (vm, service);
    }

    [Fact]
    public void AttachingDuringABlock_ShowsTheNoticeWithTheTimeLeft()
    {
        var (vm, _) = Attached(Start.AddSeconds(30));

        vm.IsPhonePairingPaused.Should().BeTrue();
        vm.PhonePairingPausedText.Should().Contain("0:30");
    }

    [Fact]
    public void ATickCountsTheNoticeDown()
    {
        var (vm, _) = Attached(Start.AddSeconds(30));

        _now = Start.AddSeconds(10);
        vm.OnPhonePairingBlockTick();

        vm.PhonePairingPausedText.Should().Contain("0:20");
        vm.IsPhonePairingPaused.Should().BeTrue();
    }

    [Fact]
    public void APartSecondLeft_RoundsUp()
    {
        var (vm, _) = Attached(Start.AddSeconds(30));

        _now = Start.AddSeconds(10.5);
        vm.OnPhonePairingBlockTick();
        vm.PhonePairingPausedText.Should().Contain("0:20");

        _now = Start.AddSeconds(29.2);
        vm.OnPhonePairingBlockTick();
        vm.PhonePairingPausedText.Should().Contain("0:01");
    }

    [Fact]
    public void AtTheInstantItself_TheNoticeIsHidden()
    {
        var (vm, _) = Attached(Start.AddSeconds(30));

        _now = Start.AddSeconds(30);
        vm.IsPhonePairingPaused.Should().BeFalse("the host stops refusing at the instant itself");
        vm.OnPhonePairingBlockTick();

        vm.IsPhonePairingPaused.Should().BeFalse();
        vm.PhonePairingBlockedUntil.Should().BeNull("the tick that finds the block over clears it");
    }

    [Fact]
    public void AClearedBlock_HidesTheNoticeAtOnce()
    {
        var (vm, _) = Attached(Start.AddSeconds(30));

        vm.ApplyPhonePairingBlock(null);

        vm.IsPhonePairingPaused.Should().BeFalse();
        vm.PhonePairingPausedText.Should().BeEmpty();
    }

    [Fact]
    public void ALaterStrike_ShowsTheLongerWait()
    {
        var (vm, _) = Attached(Start.AddSeconds(30));

        vm.ApplyPhonePairingBlock(Start.AddSeconds(60));

        vm.PhonePairingPausedText.Should().Contain("1:00");
        vm.ApplyPhonePairingBlock(Start.AddSeconds(900));
        vm.PhonePairingPausedText.Should().Contain("15:00");
    }

    [Fact]
    public void ClearingThePin_LeavesTheNoticeUp()
    {
        // PinCleared fires at the same moment a block starts, so it must not take the notice with it.
        var (vm, _) = Attached(Start.AddSeconds(30));

        vm.ClearActivePairingPinForTests();

        vm.IsPhonePairingPaused.Should().BeTrue();
        vm.PhonePairingPausedText.Should().Contain("0:30");
    }

    [Fact]
    public void TheNoticeNeverCarriesThePin()
    {
        var (vm, _) = Attached(Start.AddSeconds(30), active: true);
        vm.ActivePairingPin.Should().Be("123456");

        vm.PhonePairingPausedText.Should().NotBeEmpty().And.NotContain("123456");
    }

    [Fact]
    public void Attach_SubscribesToTheBlockEvent_AndARaisedBlockReachesTheNotice()
    {
        var (vm, service) = Attached(null);
        service.BlockChangedSubscribers.Should().Be(1);
        vm.IsPhonePairingPaused.Should().BeFalse();

        service.RaisePhonePairingBlockChanged(Start.AddSeconds(30));
        vm.IsPhonePairingPaused.Should().BeFalse("the event is posted, not run on the service's thread");
        _posted.Should().NotBeNull();
        _posted!();

        vm.IsPhonePairingPaused.Should().BeTrue();
        vm.PhonePairingPausedText.Should().Contain("0:30");
    }

    [Fact]
    public void Attach_PostsThePinEventsThroughTheSameSeamAsTheBlock()
    {
        var (vm, service) = Attached(null);
        var expires = Start.AddMinutes(5).ToUnixTimeMilliseconds();

        service.RaisePinDisplayed("654321", expires);
        vm.ShowPairingPin.Should().BeFalse("the event is posted, not run on the service's thread");
        _posted.Should().NotBeNull();
        var shown = _posted!;
        _posted = null;
        shown();
        vm.ActivePairingPin.Should().Be("654321");
        vm.ShowPairingPin.Should().BeTrue();

        service.RaisePinCleared();
        vm.ShowPairingPin.Should().BeTrue("the clear is posted too");
        _posted.Should().NotBeNull();
        _posted!();
        vm.ShowPairingPin.Should().BeFalse();
    }

    [Theory]
    [InlineData(30, "0:30")]
    [InlineData(60, "1:00")]
    [InlineData(61, "1:01")]
    [InlineData(900, "15:00")]
    public void TheWaitReadsAsMinutesAndSeconds(int seconds, string expected) =>
        ConnectionViewModel.FormatMinutesSeconds(seconds).Should().Be(expected);

    [Fact]
    public void TheSettingsPairingCardBindsThePauseNotice()
    {
        var flattened = Regex.Replace(
            File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "Views", "SettingsView.axaml")),
            @"\s+", " ");
        flattened.Should().NotBeEmpty();

        var borders = Regex.Matches(flattened, "<Border[^>]*>")
            .Select(m => m.Value)
            .Where(b => b.Contains("Connection.IsPhonePairingPaused"))
            .ToArray();
        borders.Should().ContainSingle("one notice, shown only while phone pairing is paused");
        borders[0].Should().Contain("IsVisible=\"{Binding Connection.IsPhonePairingPaused}\"");

        flattened.Should().Contain("{Binding Connection.PhonePairingPausedText}");
        flattened.Should().Contain("{local:Localize Settings_PhonePairingPausedTitle}");
        flattened.Should().Contain("{local:Localize Settings_PhonePairingPausedHelp}");
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}

using FluentAssertions;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class PhoneGlancePolicyTests
{
    private const int Fps = 30;
    private const int Bitrate = 6000;

    private static (PhoneGlancePolicy Policy, ManualClock Clock) Live()
    {
        var clock = new ManualClock();
        var policy = new PhoneGlancePolicy(clock);
        policy.SetPreset(Fps, Bitrate);
        policy.Update(live: true, focused: true, hovered: false, hidden: false).Action.Should().Be(GlanceAction.None);
        return (policy, clock);
    }

    private static GlanceStep Unattended(PhoneGlancePolicy policy) =>
        policy.Update(live: true, focused: false, hovered: false, hidden: false);

    [Fact]
    public void FiveSecondsUnattendedEntersGlanceAtAQuarterBitrate()
    {
        var (policy, clock) = Live();

        Unattended(policy).Action.Should().Be(GlanceAction.None);
        policy.DueIn.Should().Be(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));

        Unattended(policy).Should().Be(new GlanceStep(GlanceAction.EnterGlance, 5, Bitrate / 4));
        Unattended(policy).Action.Should().Be(GlanceAction.None, "glance is entered once");
    }

    [Fact]
    public void FourSecondsDoesNot()
    {
        var (policy, clock) = Live();

        Unattended(policy);
        clock.Advance(TimeSpan.FromSeconds(4));

        Unattended(policy).Action.Should().Be(GlanceAction.None);
        policy.DueIn.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void AttentionInsideTheFiveSecondsRestartsTheCount()
    {
        var (policy, clock) = Live();

        Unattended(policy);
        clock.Advance(TimeSpan.FromSeconds(4));
        policy.Update(live: true, focused: false, hovered: true, hidden: false).Action.Should().Be(GlanceAction.None);
        Unattended(policy);
        clock.Advance(TimeSpan.FromSeconds(4));

        Unattended(policy).Action.Should().Be(GlanceAction.None, "the five seconds must be continuous");
    }

    [Fact]
    public void FocusRestoresThePreset()
    {
        var (policy, clock) = Live();
        Unattended(policy);
        clock.Advance(TimeSpan.FromSeconds(5));
        Unattended(policy).Action.Should().Be(GlanceAction.EnterGlance);

        policy.Update(live: true, focused: true, hovered: false, hidden: false)
            .Should().Be(new GlanceStep(GlanceAction.RestorePreset, Fps, Bitrate));
        policy.Update(live: true, focused: true, hovered: false, hidden: false).Action.Should().Be(GlanceAction.None);
    }

    [Fact]
    public void HoverRestoresThePresetToo()
    {
        var (policy, _) = Live();
        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.EnterGlance);

        policy.Update(live: true, focused: false, hovered: true, hidden: false).Action.Should().Be(GlanceAction.RestorePreset);
    }

    [Fact]
    public void MinimizedGlancesAtOnce()
    {
        var (policy, _) = Live();

        policy.Update(live: true, focused: false, hovered: false, hidden: true)
            .Should().Be(new GlanceStep(GlanceAction.EnterGlance, 5, Bitrate / 4));
    }

    [Fact]
    public void FiveMinutesHiddenStops()
    {
        var (policy, clock) = Live();
        policy.Update(live: true, focused: false, hovered: false, hidden: true);

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.None);
        policy.DueIn.Should().Be(TimeSpan.FromSeconds(1));

        clock.Advance(TimeSpan.FromSeconds(1));
        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.StopIdle);
        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.None, "stopped once");
    }

    [Fact]
    public void ShowingTheWindowRestartsTheIdleCount()
    {
        var (policy, clock) = Live();
        policy.Update(live: true, focused: false, hovered: false, hidden: true);
        clock.Advance(TimeSpan.FromMinutes(4));
        policy.Update(live: true, focused: false, hovered: false, hidden: false);
        policy.Update(live: true, focused: false, hovered: false, hidden: true);
        clock.Advance(TimeSpan.FromMinutes(4));

        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.None,
            "five minutes hidden must be continuous");
    }

    [Fact]
    public void NothingHappensUnlessLive()
    {
        var clock = new ManualClock();
        var policy = new PhoneGlancePolicy(clock);
        policy.SetPreset(Fps, Bitrate);

        policy.Update(live: false, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.None);
        clock.Advance(TimeSpan.FromMinutes(10));
        policy.Update(live: false, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.None);
        policy.Update(live: false, focused: true, hovered: false, hidden: false).Action.Should().Be(GlanceAction.None);
        policy.DueIn.Should().BeNull();
    }

    [Fact]
    public void APresetChangeWhileInGlanceReEmitsEnterGlance()
    {
        var (policy, _) = Live();
        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.EnterGlance);

        policy.SetPreset(15, 2000);

        policy.Update(live: true, focused: false, hovered: false, hidden: true)
            .Should().Be(new GlanceStep(GlanceAction.EnterGlance, 5, 500));
    }

    [Fact]
    public void EndingTheSessionForgetsTheGlance()
    {
        var (policy, _) = Live();
        policy.Update(live: true, focused: false, hovered: false, hidden: true).Action.Should().Be(GlanceAction.EnterGlance);
        policy.Update(live: false, focused: true, hovered: false, hidden: false);

        policy.Update(live: true, focused: true, hovered: false, hidden: false).Action.Should().Be(GlanceAction.None,
            "a new session starts at its preset, so there is nothing to restore");
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}

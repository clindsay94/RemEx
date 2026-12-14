using FluentAssertions;
using Remex.Desktop.Services;
using Xunit;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The debounce rules behind the arrival and departure moments (RemEx-d1od5). The presence signal is
/// a level sampled every few seconds, so a reconnect can read as zero phones or two for a poll; only a
/// real arrival or a real departure may reach the user.
/// </summary>
/// <remarks>
/// Polls are 100 ms apart, far finer than the real 3 s, so whether the tracker measures an absence from
/// the last present poll or the first absent one never decides a boundary case here.
/// </remarks>
public class PresenceMomentTrackerTests
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private const string Pixel = "Pixel 9";

    private TimeSpan _now = TimeSpan.FromHours(5);
    private readonly PresenceMomentTracker _tracker;

    public PresenceMomentTrackerTests() => _tracker = new PresenceMomentTracker(() => _now);

    /// <summary>Observes every <see cref="Poll"/> for <paramref name="duration"/>; the end instant itself is not observed.</summary>
    private List<PresenceMoment> Hold(ShellConnectionState state, TimeSpan duration, string? name = Pixel)
    {
        var end = _now + duration;
        var fired = new List<PresenceMoment>();
        while (_now < end)
        {
            if (_tracker.Observe(state, name) is { } moment)
                fired.Add(moment);
            var step = end - _now;
            _now += step < Poll ? step : Poll;
        }
        return fired;
    }

    private PresenceMoment? ObserveNow(ShellConnectionState state, string? name = Pixel) => _tracker.Observe(state, name);

    /// <summary>A phone attached since start, with the start-up quiet window already behind it.</summary>
    private void SettledWithPhone()
    {
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void TheThresholdsAreTheOnesTheSpecNames()
    {
        PresenceMomentTracker.ArrivalMinAbsence.Should().Be(TimeSpan.FromMinutes(10));
        PresenceMomentTracker.DepartureDelay.Should().Be(TimeSpan.FromSeconds(60));
        PresenceMomentTracker.StartupQuiet.Should().Be(TimeSpan.FromMinutes(2));
        PresenceMomentTracker.ResumeGap.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void APhoneAlreadyAttachedAtStart_IsNotAnArrival()
    {
        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull();
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(20)).Should().BeEmpty();
    }

    [Fact]
    public void ANeverSeenPhone_CountsAsGoneSinceStart_SoTenMinutesInItArrives()
    {
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(10)).Should().BeEmpty();

        ObserveNow(ShellConnectionState.PhoneAttached).Should().Be(new PresenceMoment(PresenceMomentKind.Arrival, Pixel));
    }

    [Fact]
    public void ANeverSeenPhone_ArrivingBeforeTenMinutes_IsSilent()
    {
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(9)).Should().BeEmpty();

        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull();
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(15)).Should().BeEmpty();
    }

    [Fact]
    public void AReturnAfterExactlyTenMinutesAway_IsAnArrival()
    {
        SettledWithPhone();

        var away = Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(10));
        away.Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);

        ObserveNow(ShellConnectionState.PhoneAttached).Should().Be(new PresenceMoment(PresenceMomentKind.Arrival, Pixel));
    }

    [Fact]
    public void AReturnAfterNineMinutesFiftyNineSeconds_IsNotAnArrival()
    {
        SettledWithPhone();

        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59))
            .Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);

        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull("an absence one second short of ten minutes is not an arrival");
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void SixtySecondsAway_IsOneDeparture_CarryingTheName()
    {
        SettledWithPhone();

        var fired = Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(61));

        fired.Should().Equal(new PresenceMoment(PresenceMomentKind.Departure, Pixel));
    }

    [Fact]
    public void ADepartureFiresOnce_HoweverLongThePhoneStaysAway()
    {
        SettledWithPhone();

        var fired = Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(8));

        fired.Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);
    }

    [Fact]
    public void AFiftyNineSecondFlap_IsNeitherADepartureNorAnArrival()
    {
        SettledWithPhone();

        Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(59)).Should().BeEmpty();
        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull();
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void RepeatedShortFlaps_NeverAddUpToADeparture()
    {
        SettledWithPhone();

        for (var i = 0; i < 10; i++)
        {
            Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(45)).Should().BeEmpty($"flap {i} is only 45 s");
            Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromSeconds(5)).Should().BeEmpty();
        }
    }

    [Fact]
    public void HostDown_IsNotAbsence_SoItNeverMakesADeparture()
    {
        SettledWithPhone();

        Hold(ShellConnectionState.HostDown, TimeSpan.FromMinutes(5), name: null)
            .Should().BeEmpty("HostDown means the source is not registered yet, not that the phone left");

        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull();
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void HostDown_InTheMiddleOfAnAbsence_DoesNotDoubleTheDeparture()
    {
        SettledWithPhone();

        var fired = new List<PresenceMoment>();
        fired.AddRange(Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(20)));
        fired.AddRange(Hold(ShellConnectionState.HostDown, TimeSpan.FromSeconds(10), name: null));
        fired.AddRange(Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(3)));

        fired.Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);
    }

    [Fact]
    public void HostDown_BeforeTheFirstRealObservation_DoesNotStartTheClock()
    {
        // HostDown for 5 min, then 7 min of no phone. Counted from the first HostDown poll the phone
        // would have been "gone" 12 min; counted from the first real observation, only 7.
        Hold(ShellConnectionState.HostDown, TimeSpan.FromMinutes(5), name: null).Should().BeEmpty();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(7)).Should().BeEmpty();

        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull(
            "the start time is the first observation that is not HostDown");
    }

    [Fact]
    public void ADepartureInsideTheStartupQuiet_IsDropped_NotDeferred()
    {
        // Attached at start, gone at 30 s: the departure would land at 90 s, inside the 2 min quiet.
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromSeconds(30)).Should().BeEmpty();

        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(5))
            .Should().BeEmpty("a departure that falls inside the quiet window is dropped, and not replayed when it ends");
    }

    [Fact]
    public void ADepartureJustAfterTheStartupQuiet_Fires()
    {
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromSeconds(90)).Should().BeEmpty();

        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(2))
            .Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);
    }

    [Fact]
    public void TwoPhonesOverlapping_IsNotAnEdge_AndTheLastRealNameIsKept()
    {
        SettledWithPhone();

        var fired = new List<PresenceMoment>();
        fired.AddRange(Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromSeconds(6), name: null));
        fired.AddRange(Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(1), name: null));
        fired.Should().BeEmpty("two phones attached for a poll is still 'a phone is attached'");

        Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(61), name: null)
            .Should().Equal(new PresenceMoment(PresenceMomentKind.Departure, Pixel));
    }

    [Fact]
    public void AnArrivalWithNoNameThisPoll_UsesTheLastNameSeen()
    {
        SettledWithPhone();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(12), name: null);

        ObserveNow(ShellConnectionState.PhoneAttached, name: null)
            .Should().Be(new PresenceMoment(PresenceMomentKind.Arrival, Pixel));
    }

    [Fact]
    public void AnArrivalWithANewName_CarriesTheNewName()
    {
        SettledWithPhone();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(12), name: null);

        ObserveNow(ShellConnectionState.PhoneAttached, name: "Galaxy S26")
            .Should().Be(new PresenceMoment(PresenceMomentKind.Arrival, "Galaxy S26"));
    }

    [Fact]
    public void ANameIsNeverInvented_WhenNoPhoneHasEverReportedOne()
    {
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(11), name: null);

        ObserveNow(ShellConnectionState.PhoneAttached, name: null)
            .Should().Be(new PresenceMoment(PresenceMomentKind.Arrival, null));
    }

    [Fact]
    public void AGapLongerThanResumeGap_ReArmsTheQuietWindow_ForAnArrival()
    {
        // The PC slept with the phone gone; on wake the phone is back. That is a host start, not a moment.
        SettledWithPhone();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromMinutes(12));

        _now += TimeSpan.FromHours(2);

        ObserveNow(ShellConnectionState.PhoneAttached).Should().BeNull();
        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(3)).Should().BeEmpty();
    }

    [Fact]
    public void AGapLongerThanResumeGap_ReArmsTheQuietWindow_ForADeparture()
    {
        SettledWithPhone();

        _now += PresenceMomentTracker.ResumeGap + TimeSpan.FromSeconds(1);

        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromSeconds(10)).Should().BeEmpty();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(70))
            .Should().BeEmpty("the departure lands inside the quiet window the gap re-armed");
    }

    [Fact]
    public void AGapShorterThanResumeGap_DoesNotReArmTheQuietWindow()
    {
        SettledWithPhone();

        _now += PresenceMomentTracker.ResumeGap - TimeSpan.FromSeconds(5);

        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromSeconds(10)).Should().BeEmpty();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(70))
            .Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);
    }

    [Fact]
    public void TheReArmedQuietWindowEnds_AndMomentsResume()
    {
        SettledWithPhone();
        _now += TimeSpan.FromHours(1);

        Hold(ShellConnectionState.PhoneAttached, TimeSpan.FromMinutes(3)).Should().BeEmpty();
        Hold(ShellConnectionState.NoPhone, TimeSpan.FromSeconds(61))
            .Should().ContainSingle().Which.Kind.Should().Be(PresenceMomentKind.Departure);
    }
}

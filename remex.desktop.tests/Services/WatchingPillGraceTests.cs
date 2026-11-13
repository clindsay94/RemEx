using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The pill's hide grace (RemEx-vvzv5): a phone reconnecting goes through a take-over that briefly
/// leaves no viewer, and the pill must not blink for it; a user Stop must hide at once.
/// </summary>
public class WatchingPillGraceTests
{
    private static readonly DesktopDisplayInfo Primary = new()
    {
        DisplayId = "D1", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static DesktopViewer Viewer(string clientId) =>
        new(clientId, clientId + " phone", DesktopCaptureMode.Monitor, [Primary]);

    private static string[] Ids(IReadOnlyList<DesktopViewer> viewers) => viewers.Select(v => v.ClientId).ToArray();

    [Fact]
    public void TheSameClientBackInsideTheGraceNeverHidesThePill()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        var a = Viewer("phone-a");

        Ids(grace.Visible([a])).Should().Equal("phone-a");

        // The take-over gap: the old stream drained, the new one has not started yet.
        Ids(grace.Visible([])).Should().Equal(["phone-a"], "a dropped viewer keeps its pill through the grace");
        clock.Advance(TimeSpan.FromMilliseconds(1500));
        Ids(grace.Visible([])).Should().Equal("phone-a");

        Ids(grace.Visible([a])).Should().Equal(["phone-a"], "the same client came back, so its pill stays");
        clock.Advance(TimeSpan.FromSeconds(10));
        Ids(grace.Visible([a])).Should().Equal(["phone-a"], "the returned viewer is live, not a lingering one");
    }

    [Fact]
    public void ADroppedViewerHidesWhenTheGraceRunsOut()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);

        grace.Visible([Viewer("phone-a")]);
        grace.Visible([]);
        grace.NextDeadline.Should().Be(clock.GetUtcNow() + WatchingPillGrace.DefaultGrace);

        clock.Advance(WatchingPillGrace.DefaultGrace - TimeSpan.FromMilliseconds(1));
        grace.Visible([]).Should().ContainSingle();

        clock.Advance(TimeSpan.FromMilliseconds(1));
        grace.Visible([]).Should().BeEmpty("the grace is 2 s, not forever");
        grace.NextDeadline.Should().BeNull();
    }

    [Fact]
    public void AnExpiredGraceStaysExpired()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        grace.Visible([Viewer("phone-a")]);
        grace.Visible([]).Should().ContainSingle();

        clock.Advance(WatchingPillGrace.DefaultGrace + TimeSpan.FromMilliseconds(100));

        grace.Visible([]).Should().BeEmpty();
        grace.NextDeadline.Should().BeNull("an expired grace must not schedule another one");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        grace.Visible([]).Should().BeEmpty("a lingering pill re-armed from its own linger would never go away");
        grace.NextDeadline.Should().BeNull();
    }

    [Fact]
    public void AStoppedViewerReadWhileLiveThenDrainedGetsNoLinger()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        var a = Viewer("phone-a");
        grace.Visible([a]);
        grace.UserStopped(["phone-a"]);
        grace.Visible([a]).Should().BeEmpty();

        grace.Visible([]).Should().BeEmpty("a stopped viewer that drains is gone at once, with no 2 s linger");
        grace.NextDeadline.Should().BeNull();
    }

    [Fact]
    public void AUserStopHidesAtOnceWhileTheStreamIsStillDraining()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        var a = Viewer("phone-a");
        grace.Visible([a]);

        grace.UserStopped(["phone-a"]);

        grace.Visible([a]).Should().BeEmpty("Stop hides the pill before the host has drained the stream");
        grace.Visible([]).Should().BeEmpty("a stopped viewer that drains gets no grace");
        clock.Advance(TimeSpan.FromMilliseconds(500));
        grace.Visible([]).Should().BeEmpty();
    }

    [Fact]
    public void AStoppedViewerThatDrainsBeforeTheNextReadStillGetsNoGrace()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        grace.Visible([Viewer("phone-a")]);

        grace.UserStopped(["phone-a"]);

        grace.Visible([]).Should().BeEmpty();
    }

    [Fact]
    public void AStreamThatOutlivesItsStopIsAnnouncedAgain()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        var a = Viewer("phone-a");
        grace.Visible([a]);
        grace.UserStopped(["phone-a"]);
        grace.Visible([a]).Should().BeEmpty();

        clock.Advance(WatchingPillGrace.StopSuppression);

        Ids(grace.Visible([a])).Should().Equal(["phone-a"], "a stream must never run on unannounced");
    }

    [Fact]
    public void AnotherClientArrivingDoesNotCancelTheFirstOnesGrace()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        grace.Visible([Viewer("phone-a")]);

        Ids(grace.Visible([Viewer("phone-b")])).Should().BeEquivalentTo("phone-a", "phone-b");

        clock.Advance(WatchingPillGrace.DefaultGrace);
        Ids(grace.Visible([Viewer("phone-b")])).Should().Equal("phone-b");
    }

    [Fact]
    public void StoppingOneViewerLeavesTheOthersPill()
    {
        var clock = new ManualClock();
        var grace = new WatchingPillGrace(clock);
        var (a, b) = (Viewer("phone-a"), Viewer("phone-b"));
        grace.Visible([a, b]);

        grace.UserStopped(["phone-a"]);

        Ids(grace.Visible([a, b])).Should().Equal("phone-b");
    }

    [Fact]
    public void NothingPendingMeansNoDeadline()
    {
        var grace = new WatchingPillGrace(new ManualClock());

        grace.Visible([Viewer("phone-a")]);

        grace.NextDeadline.Should().BeNull("a live viewer needs no timer");
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}

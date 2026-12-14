using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Controls.WatchingBorder;

namespace Remex.Desktop.Tests.Controls;

/// <summary>
/// The watching border's animation as numbers (RemEx-ntn1d): phases in order, breathing in range and
/// periodic, reduced motion still, Glow never reaching into the monitor, and no jumps between phases.
/// </summary>
public class WatchingBorderTimelineTests
{
    private const double Step = 1.0 / 240.0;

    private static WatchingBorderFrame At(double t, WatchingBorderStyle style, bool reduced = false) =>
        WatchingBorderTimeline.Evaluate(t, style, reduced);

    [Fact]
    public void Aura_GoesIntroThenSettleThenResting_AtTheSpecifiedTimes()
    {
        At(0.0, WatchingBorderStyle.Aura).Phase.Should().Be(WatchingBorderPhase.Intro);
        At(2.39, WatchingBorderStyle.Aura).Phase.Should().Be(WatchingBorderPhase.Intro);
        At(2.41, WatchingBorderStyle.Aura).Phase.Should().Be(WatchingBorderPhase.Settle);
        At(3.19, WatchingBorderStyle.Aura).Phase.Should().Be(WatchingBorderPhase.Settle);
        At(3.21, WatchingBorderStyle.Aura).Phase.Should().Be(WatchingBorderPhase.Resting);
        At(600, WatchingBorderStyle.Aura).Phase.Should().Be(WatchingBorderPhase.Resting);

        var phases = Sample(0, 10, WatchingBorderStyle.Aura).Select(f => f.Phase).ToList();
        phases.Should().NotBeEmpty();
        phases.Should().BeInAscendingOrder("a phase never comes back once it has passed");
    }

    [Fact]
    public void Aura_BloomsIntoTheMonitorDuringTheIntro_ThenBreathesSmallerAtRest()
    {
        At(1.6, WatchingBorderStyle.Aura).Bloom.Should().BeApproximately(1f, 0.001f, "the bloom peaks before the settle");
        At(1.6, WatchingBorderStyle.Aura).DotAlpha.Should().BeGreaterThan(0.9f);

        var rest = WatchingBorderTimeline.RestingStart(WatchingBorderStyle.Aura);
        var resting = Sample(rest, 60, WatchingBorderStyle.Aura).ToList();
        resting.Should().NotBeEmpty();
        resting.Should().OnlyContain(f => f.DotAlpha == 0 && f.LineAlpha == 1);

        var blooms = resting.Select(f => f.Bloom).ToList();
        blooms.Min().Should().BeApproximately(0f, 0.001f, "it gathers all the way back to the line");
        blooms.Max().Should().BeApproximately(WatchingBorderTimeline.AuraRestBloom, 0.001f);
        WatchingBorderTimeline.AuraRestBloom.Should().BeInRange(0.3f, 0.8f, "smaller than when it first appears, but plainly growing");
        resting.Should().OnlyContain(f => f.Bloom == 0 || f.BloomAlpha > 0, "a swell that is not painted is no swell");

        At(rest, WatchingBorderStyle.Aura).Bloom.Should().BeApproximately(0f, 1e-4f, "the settle hands over at nothing");
        for (var t = rest; t < rest + 20; t += 0.37)
        {
            At(t + WatchingBorderTimeline.BreathPeriodSeconds, WatchingBorderStyle.Aura).Bloom
                .Should().BeApproximately(At(t, WatchingBorderStyle.Aura).Bloom, 1e-4f, "it swells once per breath");
        }
    }

    [Theory]
    [InlineData(WatchingBorderStyle.Aura, WatchingBorderTimeline.AuraBreathLow)]
    [InlineData(WatchingBorderStyle.Glow, WatchingBorderTimeline.GlowBreathLow)]
    public void Breath_StaysInRange_ReachesBothEnds_AndRepeatsEveryFiveSeconds(WatchingBorderStyle style, float low)
    {
        var rest = WatchingBorderTimeline.RestingStart(style);
        var breaths = Sample(rest, rest + 20, style).Select(f => f.Breath).ToList();

        breaths.Should().NotBeEmpty();
        breaths.Should().OnlyContain(b => b >= low - 1e-4f && b <= 1f + 1e-4f);
        breaths.Min().Should().BeApproximately(low, 0.001f);
        breaths.Max().Should().BeApproximately(1f, 0.001f);

        for (var t = rest; t < rest + 20; t += 0.37)
            At(t + 5, style).Breath.Should().BeApproximately(At(t, style).Breath, 1e-4f);
    }

    [Fact]
    public void Aura_GradientTravelsOneLapPerFortySeconds()
    {
        At(0, WatchingBorderStyle.Aura).GradientDegrees.Should().BeApproximately(0, 1e-3f);
        At(10, WatchingBorderStyle.Aura).GradientDegrees.Should().BeApproximately(90, 1e-3f);
        At(50, WatchingBorderStyle.Aura).GradientDegrees.Should().BeApproximately(90, 1e-3f);
    }

    [Fact]
    public void Glow_NeverReachesIntoTheMonitor_DrawsOnOverTheIntro_AndHoldsItsGradient()
    {
        var frames = Sample(0, 30, WatchingBorderStyle.Glow).ToList();
        frames.Should().NotBeEmpty();
        frames.Should().OnlyContain(f => f.Bloom == 0 && f.BloomAlpha == 0 && f.DotAlpha == 0 && f.MoteAlpha == 0);
        frames.Should().OnlyContain(f => f.GradientDegrees == 0, "Glow's gradient does not travel");

        At(0, WatchingBorderStyle.Glow).DrawOn.Should().Be(0);
        At(0.6, WatchingBorderStyle.Glow).DrawOn.Should().BeInRange(0.3f, 0.7f);
        At(WatchingBorderTimeline.GlowIntroSeconds, WatchingBorderStyle.Glow).DrawOn.Should().Be(1);
        var intro = Sample(0, WatchingBorderTimeline.GlowIntroSeconds, WatchingBorderStyle.Glow).Select(f => f.DrawOn).ToList();
        intro.Should().BeInAscendingOrder("the line only ever draws further on");
        At(WatchingBorderTimeline.GlowIntroSeconds + 0.01, WatchingBorderStyle.Glow).Phase.Should().Be(WatchingBorderPhase.Resting);
    }

    [Theory]
    [InlineData(WatchingBorderStyle.Aura)]
    [InlineData(WatchingBorderStyle.Glow)]
    public void ReducedMotion_IsAStillLineAtEightyPercent_AfterAShortFade(WatchingBorderStyle style)
    {
        At(0, style, reduced: true).Presence.Should().Be(0);
        var settled = Sample(WatchingBorderTimeline.ReducedFadeSeconds, 30, style, reduced: true).ToList();
        settled.Should().NotBeEmpty();

        var first = settled[0];
        first.LineAlpha.Should().BeApproximately(WatchingBorderTimeline.ReducedLineAlpha, 1e-6f);
        first.Bloom.Should().Be(0);
        first.MoteAlpha.Should().Be(0);
        settled.Should().OnlyContain(f => f == first, "nothing moves under reduced motion");

        WatchingBorderTimeline.FrameInterval(1, style, reducedMotion: true).Should().BeNull("a still border needs no frame timer");
    }

    [Theory]
    [InlineData(WatchingBorderStyle.Aura, false)]
    [InlineData(WatchingBorderStyle.Glow, false)]
    [InlineData(WatchingBorderStyle.Aura, true)]
    public void NoValueJumpsBetweenFrames_IncludingAcrossPhaseBoundaries(WatchingBorderStyle style, bool reduced)
    {
        var previous = At(0, style, reduced);
        var count = 0;
        for (var t = Step; t < 12; t += Step, count++)
        {
            var next = At(t, style, reduced);
            foreach (var (name, a, b) in Pairs(previous, next))
                Math.Abs(b - a).Should().BeLessThan(0.05f, $"{name} jumped at t={t:F4}");
            AngleStep(previous.GradientDegrees, next.GradientDegrees).Should().BeLessThan(0.1f);
            previous = next;
        }

        count.Should().BeGreaterThan(1000, "the sweep must actually cross the phase boundaries");
    }

    [Theory]
    [InlineData(WatchingBorderStyle.Aura, 0.0, 17)]
    [InlineData(WatchingBorderStyle.Aura, 30.0, 17)]
    [InlineData(WatchingBorderStyle.Glow, 0.5, 17)]
    [InlineData(WatchingBorderStyle.Glow, 30.0, 100)]
    public void FrameRate_IsCappedPerStyleAndPhase(WatchingBorderStyle style, double t, int maxMilliseconds)
    {
        var interval = WatchingBorderTimeline.FrameInterval(t, style, reducedMotion: false);
        interval.Should().NotBeNull();
        interval!.Value.TotalMilliseconds.Should().BeGreaterThan(maxMilliseconds - 2).And.BeLessThanOrEqualTo(maxMilliseconds);
    }

    [Theory]
    [InlineData(null, WatchingBorderStyle.Aura)]
    [InlineData("", WatchingBorderStyle.Aura)]
    [InlineData("Sparkles", WatchingBorderStyle.Aura)]
    [InlineData(WatchingBorderStyles.Aura, WatchingBorderStyle.Aura)]
    [InlineData(WatchingBorderStyles.Glow, WatchingBorderStyle.Glow)]
    public void AStoredStyle_ReadsBack_AndAnythingUnknownIsAura(string? stored, WatchingBorderStyle expected)
    {
        WatchingBorderTimeline.ParseStyle(stored).Should().Be(expected);
        WatchingBorderTimeline.ParseStyle(WatchingBorderTimeline.ToStored(expected)).Should().Be(expected);
    }

    [Fact]
    public void TheOutroFadesOutOverThreeHundredMilliseconds()
    {
        WatchingBorderTimeline.Outro(0, reducedMotion: false).Should().Be(1);
        WatchingBorderTimeline.Outro(0.15, reducedMotion: false).Should().BeApproximately(0.5f, 1e-3f);
        WatchingBorderTimeline.Outro(0.3, reducedMotion: false).Should().Be(0);
    }

    private static IEnumerable<WatchingBorderFrame> Sample(double from, double to, WatchingBorderStyle style, bool reduced = false)
    {
        for (var t = from; t <= to; t += 0.01) yield return At(t, style, reduced);
    }

    private static IEnumerable<(string, float, float)> Pairs(WatchingBorderFrame a, WatchingBorderFrame b)
    {
        yield return (nameof(a.Bloom), a.Bloom, b.Bloom);
        yield return (nameof(a.BloomAlpha), a.BloomAlpha, b.BloomAlpha);
        yield return (nameof(a.DotAlpha), a.DotAlpha, b.DotAlpha);
        yield return (nameof(a.DrawOn), a.DrawOn, b.DrawOn);
        yield return (nameof(a.LineAlpha), a.LineAlpha, b.LineAlpha);
        yield return (nameof(a.GlowAlpha), a.GlowAlpha, b.GlowAlpha);
        yield return (nameof(a.Breath), a.Breath, b.Breath);
        yield return (nameof(a.MoteAlpha), a.MoteAlpha, b.MoteAlpha);
        yield return (nameof(a.Presence), a.Presence, b.Presence);
    }

    private static float AngleStep(float a, float b)
    {
        var d = Math.Abs(b - a) % 360f;
        return d > 180f ? 360f - d : d;
    }
}

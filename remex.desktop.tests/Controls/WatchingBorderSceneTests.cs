using FluentAssertions;
using Remex.Desktop.Controls.WatchingBorder;

namespace Remex.Desktop.Tests.Controls;

/// <summary>The Aura's blobs and motes come from a seeded generator (RemEx-ntn1d), so frames are stable.</summary>
public class WatchingBorderSceneTests
{
    [Fact]
    public void TheSameSeedGivesTheSameScene_AndAnotherSeedDoesNot()
    {
        var a = WatchingBorderScene.Generate(42);
        var b = WatchingBorderScene.Generate(42);
        var c = WatchingBorderScene.Generate(43);

        a.Blobs.Should().Equal(b.Blobs);
        a.Motes.Should().Equal(b.Motes);
        a.LineMotes.Should().Equal(b.LineMotes);
        a.Motes.Should().NotEqual(c.Motes);
    }

    [Fact]
    public void TheIntroHasSeventyOddVariedShapes_AFewOfWhichFlare()
    {
        var scene = WatchingBorderScene.Generate(0x5EED);

        scene.Motes.Should().HaveCount(WatchingBorderScene.MoteCount).And.HaveCountGreaterThan(60);
        scene.Motes.Select(m => m.Shape).Distinct().Should().BeEquivalentTo(Enum.GetValues<WatchingBorderShape>());
        scene.Motes.Should().OnlyContain(m => m.Size >= 4f && m.Size <= 14f);
        (scene.Motes.Max(m => m.Size) / scene.Motes.Min(m => m.Size)).Should().BeGreaterThan(2.5f);
        scene.Motes.Should().OnlyContain(m => m.TwinklePeriod >= 0.8f && m.TwinklePeriod <= 2.2f);
        scene.Motes.Select(m => m.TwinklePeriod).Distinct().Should().HaveCountGreaterThan(50, "each twinkles on its own period");
        scene.Motes.Select(m => m.Colour).Distinct().Should().HaveCount(WatchingBorderPearl.Count);

        var flares = scene.Motes.Where(m => m.FlareAt >= 0).ToList();
        flares.Should().HaveCount(WatchingBorderScene.FlareCount);
        flares.Should().OnlyContain(m => m.Shape == WatchingBorderShape.Sparkle && m.Size >= 10f);
        flares.Should().OnlyContain(m => m.FlareAt < WatchingBorderTimeline.AuraIntroSeconds, "they flare during the intro");
    }

    [Fact]
    public void Blobs_DifferFromTheirNeighbours_AndVaryInSizeSpeedAndDirection()
    {
        var blobs = WatchingBorderScene.Generate(0x5EED).Blobs;

        blobs.Should().HaveCount(WatchingBorderScene.BlobCount);
        for (var i = 0; i < blobs.Length; i++)
        {
            var next = blobs[(i + 1) % blobs.Length];
            blobs[i].Colour.Should().NotBe(next.Colour, $"blob {i} and its neighbour, wrapping round the corner");
            blobs[i].NextColour.Should().Be(next.Colour, "it cross-fades toward its neighbour");
        }

        blobs.Select(b => b.Colour).Distinct().Should().HaveCountGreaterThan(3);
        (blobs.Max(b => b.Radius) / blobs.Min(b => b.Radius)).Should().BeGreaterThan(2f, "sizes vary by up to about 3x");
        blobs.Should().Contain(b => b.Speed > 0).And.Contain(b => b.Speed < 0);
        blobs.Select(b => Math.Abs(b.Speed)).Distinct().Should().HaveCount(blobs.Length);
    }

    [Fact]
    public void RestingMotes_AreThirtyOrSo_AndStayInsideThePerimeterBand()
    {
        var scene = WatchingBorderScene.Generate(0x5EED);

        scene.LineMotes.Should().HaveCount(WatchingBorderScene.LineMoteCount).And.HaveCountGreaterThanOrEqualTo(30);
        scene.LineMotes.Should().OnlyContain(m => Math.Abs(m.Offset) <= WatchingBorderScene.LineMoteMaxOffset);
        scene.LineMotes.Should().OnlyContain(m => m.Size <= WatchingBorderScene.LineMoteMaxSize);

        // Furthest any of its halo can reach from the monitor edge.
        var reach = WatchingBorderRenderer.InsetLogical + WatchingBorderScene.LineMoteMaxOffset
            + (WatchingBorderScene.LineMoteMaxSize / 2f * 1.15f * WatchingBorderScene.HaloScale);
        reach.Should().BeLessThan(WatchingBorderRenderer.BandLogical(WatchingBorderStyle.Aura));
    }

    [Theory]
    [InlineData(0.0f, 10f, 10f, 0f, 1f)]
    [InlineData(0.25f, 160f, 10f, 0f, 1f)]
    [InlineData(0.4f, 210f, 50f, -1f, 0f)]
    [InlineData(0.6f, 150f, 110f, 0f, -1f)]
    [InlineData(0.9f, 10f, 70f, 1f, 0f)]
    [InlineData(1.25f, 160f, 10f, 0f, 1f)]
    public void PerimeterPoint_WalksClockwiseFromTheTopLeft_WithANormalPointingInward(
        float p, float x, float y, float nx, float ny)
    {
        // A 220 x 120 area inset 10: the rectangle is 200 x 100, perimeter 600.
        var point = WatchingBorderScene.PerimeterPoint(p, 220, 120, 10);

        point.X.Should().BeApproximately(x, 0.01f);
        point.Y.Should().BeApproximately(y, 0.01f);
        point.NormalX.Should().Be(nx);
        point.NormalY.Should().Be(ny);
    }
}

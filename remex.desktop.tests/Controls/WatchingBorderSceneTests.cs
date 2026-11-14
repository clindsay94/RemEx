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
    public void TheSceneHasSeveralDozenShapesOfEveryKind_InThreeColours()
    {
        var scene = WatchingBorderScene.Generate(7);

        scene.Blobs.Should().HaveCount(WatchingBorderScene.BlobCount);
        scene.Motes.Should().HaveCount(WatchingBorderScene.MoteCount);
        scene.Motes.Select(m => m.Shape).Distinct().Should().BeEquivalentTo(Enum.GetValues<WatchingBorderShape>());
        scene.Motes.Select(m => m.Colour).Should().OnlyContain(c => c >= 0 && c <= 2);
        scene.Blobs.Select(b => b.Colour).Distinct().Should().HaveCount(3);
    }

    [Fact]
    public void RestingMotesStayCloseEnoughToTheLineToKeepOutOfTheMonitorInterior()
    {
        var scene = WatchingBorderScene.Generate(0x5EED);

        scene.LineMotes.Should().NotBeEmpty();
        scene.LineMotes.Should().OnlyContain(m => Math.Abs(m.Offset) <= WatchingBorderScene.LineMoteMaxOffset);
        (WatchingBorderRenderer.InsetLogical + WatchingBorderScene.LineMoteMaxOffset + 5f)
            .Should().BeLessThan(WatchingBorderRenderer.BandLogical(WatchingBorderStyle.Aura));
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

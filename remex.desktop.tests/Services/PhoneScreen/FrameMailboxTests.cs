using FluentAssertions;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class FrameMailboxTests
{
    private static byte[] Solid(int width, int height, byte value) =>
        Enumerable.Repeat(value, width * height * 4).ToArray();

    [Fact]
    public void ANewerFrameReplacesAnUntakenOne()
    {
        var mailbox = new FrameMailbox();

        mailbox.Offer(2, 2, 8, Solid(2, 2, 1), sequence: 1).Should().BeTrue();
        mailbox.Offer(2, 2, 8, Solid(2, 2, 2), sequence: 2).Should().BeTrue();

        mailbox.TryTake(out var frame).Should().BeTrue();
        frame.Sequence.Should().Be(2);
        frame.Pixels.Take(16).Should().AllSatisfy(b => b.Should().Be(2));
        mailbox.Dropped.Should().Be(1, "the first frame was overwritten before anyone took it");
        mailbox.TryTake(out _).Should().BeFalse("there is one slot, not a queue");
    }

    [Fact]
    public void OnlyOneWakeIsOutstanding()
    {
        var mailbox = new FrameMailbox();
        var wakes = 0;
        mailbox.FrameAvailable += () => wakes++;

        mailbox.Offer(2, 2, 8, Solid(2, 2, 1), 1);
        mailbox.Offer(2, 2, 8, Solid(2, 2, 2), 2);
        mailbox.Offer(2, 2, 8, Solid(2, 2, 3), 3);
        wakes.Should().Be(1, "only the empty-to-full edge wakes the UI");

        mailbox.TryTake(out _).Should().BeTrue();
        mailbox.Offer(2, 2, 8, Solid(2, 2, 4), 4);
        wakes.Should().Be(2, "a taken slot is empty again, so the next frame wakes once more");
    }

    [Fact]
    public void AShortBufferIsDropped()
    {
        var mailbox = new FrameMailbox();
        var wakes = 0;
        mailbox.FrameAvailable += () => wakes++;

        mailbox.Offer(4, 4, 16, new byte[63], 1).Should().BeFalse();
        mailbox.Offer(0, 4, 16, new byte[64], 2).Should().BeFalse("a zero width is not a frame");
        mailbox.Offer(8193, 1, 8193 * 4, new byte[8193 * 4], 3).Should().BeFalse("wider than any decoder output");
        mailbox.Offer(4, 4, 12, new byte[64], 4).Should().BeFalse("a stride narrower than a row");

        mailbox.TryTake(out _).Should().BeFalse();
        wakes.Should().Be(0);
        mailbox.Dropped.Should().Be(4);
    }

    [Fact]
    public void StrideWiderThanWidthIsCompacted()
    {
        var mailbox = new FrameMailbox();
        // Two pixels per row, padded to 12 bytes; the padding is 0xEE and must not survive.
        byte[] source =
        [
            1, 2, 3, 4, 5, 6, 7, 8, 0xEE, 0xEE, 0xEE, 0xEE,
            9, 10, 11, 12, 13, 14, 15, 16, 0xEE, 0xEE, 0xEE, 0xEE,
        ];

        // The last row needs no padding after it.
        mailbox.Offer(2, 2, 12, source.AsSpan(0, 20), 7).Should().BeTrue();

        mailbox.TryTake(out var frame).Should().BeTrue();
        frame.Width.Should().Be(2);
        frame.Height.Should().Be(2);
        frame.Stride.Should().Be(8);
        frame.Pixels.Take(16).Should().Equal(Enumerable.Range(1, 16).Select(i => (byte)i));
    }

    [Fact]
    public void ResetDropsThePendingFrame()
    {
        var mailbox = new FrameMailbox();
        var wakes = 0;
        mailbox.FrameAvailable += () => wakes++;

        mailbox.Offer(2, 2, 8, Solid(2, 2, 1), 1);
        mailbox.Reset();

        mailbox.TryTake(out _).Should().BeFalse();

        mailbox.Offer(2, 2, 8, Solid(2, 2, 2), 2);
        wakes.Should().Be(2, "after a reset the slot is empty, so a new frame wakes the UI again");
        mailbox.TryTake(out var frame).Should().BeTrue();
        frame.Sequence.Should().Be(2);
    }

    [Fact]
    public void ATakenFrameIsNotOverwrittenByTheNextOffer()
    {
        var mailbox = new FrameMailbox();
        mailbox.Offer(2, 2, 8, Solid(2, 2, 1), 1);
        mailbox.TryTake(out var taken).Should().BeTrue();

        mailbox.Offer(2, 2, 8, Solid(2, 2, 9), 2);

        taken.Pixels.Take(16).Should().AllSatisfy(b => b.Should().Be(1), "the UI may still be copying the taken buffer");
    }
}

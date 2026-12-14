using System.Buffers.Binary;
using Remex.Core.Models;

namespace Remex.Core.Tests;

/// <summary>
/// The phone-to-PC video frame header (RemEx-lycq5, spec §3.3): 28 bytes, magic <c>RPXF</c>, and never
/// confusable with the PC's own <c>RDXF</c> desktop frames.
/// </summary>
public class PhoneFrameEnvelopeTests
{
    private static readonly byte[] AccessUnit = [0, 0, 0, 1, 0x65, 0x88, 0x84, 0x21];

    [Fact]
    public void RoundTrips()
    {
        var frame = PhoneFrameEnvelope.Wrap(AccessUnit, streamSerial: 3, sequence: 41, PhoneFrameCodec.H264, PhoneFrameFlags.KeyFrame);

        // The byte layout is the cross-unit contract the Kotlin writer is built against, so it is
        // pinned here rather than only the round trip, which would pass on any self-consistent layout.
        Assert.Equal(PhoneFrameEnvelope.HeaderSize + AccessUnit.Length, frame.Length);
        Assert.Equal("RPXF"u8.ToArray(), frame[..4]);
        Assert.Equal(new byte[] { 1, 1, 1, 0 }, frame[4..8]);
        Assert.Equal(3, BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(8, 8)));
        Assert.Equal(41, BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(16, 8)));
        Assert.Equal(AccessUnit.Length, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(24, 4)));

        Assert.True(PhoneFrameEnvelope.TryRead(frame, out var header, out var payload));
        Assert.Equal(3, header.StreamSerial);
        Assert.Equal(41, header.Sequence);
        Assert.Equal(PhoneFrameCodec.H264, header.Codec);
        Assert.Equal(PhoneFrameFlags.KeyFrame, header.Flags);
        Assert.Equal(AccessUnit, payload.ToArray());
    }

    [Fact]
    public void WriteHeaderMatchesWrap()
    {
        var header = new byte[PhoneFrameEnvelope.HeaderSize];
        PhoneFrameEnvelope.WriteHeader(header, AccessUnit.Length, 9, 2, PhoneFrameCodec.H264);

        var frame = PhoneFrameEnvelope.Wrap(AccessUnit, 9, 2, PhoneFrameCodec.H264);

        Assert.Equal(header, frame[..PhoneFrameEnvelope.HeaderSize]);
    }

    [Fact]
    public void RejectsTheDesktopMagic()
    {
        // A desktop frame carries the same codec byte (H.264 = 1), so only the magic tells them apart.
        var desktop = DesktopFrameEnvelope.Wrap(AccessUnit, 3, 41, DesktopCodecKind.H264, DesktopFrameFlags.KeyFrame);
        Assert.False(PhoneFrameEnvelope.TryRead(desktop, out _, out _));

        var phone = PhoneFrameEnvelope.Wrap(AccessUnit, 3, 41, PhoneFrameCodec.H264);
        "RDXF"u8.CopyTo(phone);
        Assert.False(PhoneFrameEnvelope.TryRead(phone, out _, out _));

        "RDXC"u8.CopyTo(phone);
        Assert.False(PhoneFrameEnvelope.TryRead(phone, out _, out _));
    }

    [Fact]
    public void RejectsATruncatedHeader()
    {
        var frame = PhoneFrameEnvelope.Wrap([], 1, 1, PhoneFrameCodec.H264);
        Assert.True(PhoneFrameEnvelope.TryRead(frame, out _, out _));

        Assert.False(PhoneFrameEnvelope.TryRead(frame.AsSpan(0, PhoneFrameEnvelope.HeaderSize - 1), out _, out _));
        Assert.False(PhoneFrameEnvelope.TryRead(frame.AsSpan(0, 4), out _, out _));
        Assert.False(PhoneFrameEnvelope.TryRead(ReadOnlySpan<byte>.Empty, out _, out _));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void RejectsALengthThatDisagreesWithTheFrame(int delta)
    {
        var frame = PhoneFrameEnvelope.Wrap(AccessUnit, 1, 1, PhoneFrameCodec.H264);
        var claimed = delta is int.MinValue or int.MaxValue ? delta : AccessUnit.Length + delta;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(24, 4), claimed);

        Assert.False(PhoneFrameEnvelope.TryRead(frame, out _, out _));
    }

    [Fact]
    public void RejectsAnOversizePayload()
    {
        var oversize = new byte[PhoneFrameEnvelope.HeaderSize + PhoneFrameEnvelope.MaxPayloadBytes + 1];
        PhoneFrameEnvelope.WriteHeader(oversize, 0, 1, 1, PhoneFrameCodec.H264);
        BinaryPrimitives.WriteInt32LittleEndian(oversize.AsSpan(24, 4), PhoneFrameEnvelope.MaxPayloadBytes + 1);

        Assert.False(PhoneFrameEnvelope.TryRead(oversize, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PhoneFrameEnvelope.WriteHeader(new byte[PhoneFrameEnvelope.HeaderSize], PhoneFrameEnvelope.MaxPayloadBytes + 1, 1, 1, PhoneFrameCodec.H264));

        // The limit itself is allowed.
        var atLimit = new byte[PhoneFrameEnvelope.HeaderSize + PhoneFrameEnvelope.MaxPayloadBytes];
        PhoneFrameEnvelope.WriteHeader(atLimit, PhoneFrameEnvelope.MaxPayloadBytes, 1, 1, PhoneFrameCodec.H264);
        Assert.True(PhoneFrameEnvelope.TryRead(atLimit, out _, out var payload));
        Assert.Equal(PhoneFrameEnvelope.MaxPayloadBytes, payload.Length);
    }

    [Fact]
    public void RejectsAnUnknownVersionOrCodec()
    {
        var frame = PhoneFrameEnvelope.Wrap(AccessUnit, 1, 1, PhoneFrameCodec.H264);

        var version = (byte[])frame.Clone();
        version[4] = 2;
        Assert.False(PhoneFrameEnvelope.TryRead(version, out _, out _));

        var codec = (byte[])frame.Clone();
        codec[5] = 0;
        Assert.False(PhoneFrameEnvelope.TryRead(codec, out _, out _));
    }
}

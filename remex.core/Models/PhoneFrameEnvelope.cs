using System.Buffers.Binary;

namespace Remex.Core.Models;

/// <summary>The video codec of a phone screen frame. Byte 5 of the header.</summary>
public enum PhoneFrameCodec : byte
{
    H264 = 1,
}

[Flags]
public enum PhoneFrameFlags : byte
{
    None = 0,
    KeyFrame = 1 << 0,
}

public readonly record struct PhoneFrameEnvelopeHeader(
    long StreamSerial,
    long Sequence,
    PhoneFrameCodec Codec,
    PhoneFrameFlags Flags);

/// <summary>
/// One binary message on <c>/ws/phone-screen</c>: a 28-byte header and one Annex B access unit
/// (RemEx-lycq5, spec §3.3). The layout copies <see cref="DesktopFrameEnvelope"/> with magic <c>RPXF</c>;
/// <c>RDXF</c> and <c>RDXC</c> are never reused, so a frame can never be read as the other direction's.
/// </summary>
public static class PhoneFrameEnvelope
{
    private static ReadOnlySpan<byte> Magic => "RPXF"u8;
    public const byte Version = 1;
    public const int HeaderSize = 28;

    /// <summary>
    /// Largest access unit accepted. A 1600-pixel H.264 keyframe is a few hundred KB; anything near this
    /// is a broken or hostile sender, and the PC must not buffer it.
    /// </summary>
    public const int MaxPayloadBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Writes the <see cref="HeaderSize"/>-byte header for a payload of <paramref name="payloadLength"/>
    /// bytes into <paramref name="destination"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <see cref="HeaderSize"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="payloadLength"/> is negative or larger than <see cref="MaxPayloadBytes"/>.
    /// </exception>
    public static void WriteHeader(
        Span<byte> destination,
        int payloadLength,
        long streamSerial,
        long sequence,
        PhoneFrameCodec codec,
        PhoneFrameFlags flags = PhoneFrameFlags.None)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(payloadLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(payloadLength, MaxPayloadBytes);
        if (destination.Length < HeaderSize)
        {
            throw new ArgumentException(
                $"A frame header needs {HeaderSize} bytes; got {destination.Length}.", nameof(destination));
        }

        Magic.CopyTo(destination);
        destination[4] = Version;
        destination[5] = (byte)codec;
        destination[6] = (byte)flags;
        destination[7] = 0;
        BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(8, 8), streamSerial);
        BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(16, 8), sequence);
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(24, 4), payloadLength);
    }

    /// <summary>Builds one contiguous header + payload buffer.</summary>
    public static byte[] Wrap(
        ReadOnlySpan<byte> payload,
        long streamSerial,
        long sequence,
        PhoneFrameCodec codec,
        PhoneFrameFlags flags = PhoneFrameFlags.None)
    {
        var buffer = new byte[HeaderSize + payload.Length];
        WriteHeader(buffer, payload.Length, streamSerial, sequence, codec, flags);
        payload.CopyTo(buffer.AsSpan(HeaderSize));
        return buffer;
    }

    /// <summary>
    /// Reads a frame from the network. False for anything that is not exactly one well-formed phone frame:
    /// wrong magic or version, an unknown codec, or a length that disagrees with the frame or exceeds
    /// <see cref="MaxPayloadBytes"/>.
    /// </summary>
    public static bool TryRead(
        ReadOnlySpan<byte> frame,
        out PhoneFrameEnvelopeHeader header,
        out ReadOnlySpan<byte> payload)
    {
        header = default;
        payload = default;

        if (frame.Length < HeaderSize ||
            !frame[..4].SequenceEqual(Magic) ||
            frame[4] != Version ||
            frame[5] != (byte)PhoneFrameCodec.H264)
        {
            return false;
        }

        var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(24, 4));
        if (payloadLength < 0 || payloadLength > MaxPayloadBytes || frame.Length - HeaderSize != payloadLength)
        {
            return false;
        }

        header = new PhoneFrameEnvelopeHeader(
            BinaryPrimitives.ReadInt64LittleEndian(frame.Slice(8, 8)),
            BinaryPrimitives.ReadInt64LittleEndian(frame.Slice(16, 8)),
            (PhoneFrameCodec)frame[5],
            (PhoneFrameFlags)frame[6]);
        payload = frame[HeaderSize..];
        return true;
    }
}

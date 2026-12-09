using System.Buffers.Binary;

namespace V12.Voice;

/// <summary>Optional hints carried beside the payload.</summary>
[Flags]
public enum VoicePacketFlags : byte
{
    None = 0,

    /// <summary>
    /// The sender's gate was open but the frame is a comfort/noise frame. Receivers
    /// may play it at low volume instead of treating it as speech.
    /// </summary>
    ComfortNoise = 1,
}

/// <summary>
/// Fixed header that precedes every voice frame.
/// <para>
/// Twelve bytes, little endian. The speaker id travels in the packet so the
/// receiver can position the voice without a lookup, and so the host can rewrite
/// it with the authenticated sender id before relaying. Timestamps are in samples
/// at the configured rate and advance even when the gate suppresses a frame, which
/// lets the receiver spot a discontinuity instead of concealing it forever.
/// </para>
/// </summary>
public readonly struct VoicePacketHeader
{
    public const byte CurrentVersion = 1;

    public VoicePacketHeader(ushort sequence, uint speakerId, uint timestamp, VoicePacketFlags flags = VoicePacketFlags.None)
    {
        Version = CurrentVersion;
        Sequence = sequence;
        SpeakerId = speakerId;
        Timestamp = timestamp;
        Flags = flags;
    }

    public byte Version { get; init; }
    public VoicePacketFlags Flags { get; init; }
    public ushort Sequence { get; init; }
    public uint SpeakerId { get; init; }

    /// <summary>Sample position at the sender, wrapping every ~24.8 hours at 48 kHz.</summary>
    public uint Timestamp { get; init; }
}

/// <summary>Wire framing for one voice packet: a <see cref="VoicePacketHeader"/> plus an Opus payload.</summary>
public static class VoicePacket
{
    public const int HeaderSize = 12;

    /// <summary>
    /// Largest payload accepted. Well under LiteNetLib's unreliable MTU, so a voice
    /// frame never fragments and never escalates to a reliable channel.
    /// </summary>
    public const int MaxPayloadSize = 1_200;

    /// <summary>Writes a header and payload into <paramref name="destination"/>. Returns bytes written.</summary>
    public static int Write(Span<byte> destination, in VoicePacketHeader header, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayloadSize)
            throw new ArgumentOutOfRangeException(nameof(payload), payload.Length,
                $"A voice payload cannot exceed {MaxPayloadSize} bytes.");

        int total = HeaderSize + payload.Length;
        if (destination.Length < total)
            throw new ArgumentException($"Destination needs {total} bytes.", nameof(destination));

        destination[0] = header.Version;
        destination[1] = (byte)header.Flags;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], header.Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], header.SpeakerId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], header.Timestamp);
        payload.CopyTo(destination[HeaderSize..]);
        return total;
    }

    /// <summary>Reads a packet. Returns false for a short, truncated or wrong-version frame.</summary>
    public static bool TryRead(
        ReadOnlySpan<byte> source,
        out VoicePacketHeader header,
        out ReadOnlySpan<byte> payload)
    {
        header = default;
        payload = default;

        if (source.Length < HeaderSize)
            return false;

        if (source[0] != VoicePacketHeader.CurrentVersion)
            return false;

        int payloadLength = source.Length - HeaderSize;
        if (payloadLength > MaxPayloadSize)
            return false;

        header = new VoicePacketHeader(
            BinaryPrimitives.ReadUInt16LittleEndian(source[2..]),
            BinaryPrimitives.ReadUInt32LittleEndian(source[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(source[8..]),
            (VoicePacketFlags)source[1]);

        payload = source.Slice(HeaderSize, payloadLength);
        return true;
    }

    /// <summary>
    /// Rewrites only the speaker id in an already framed packet. Used by the host to
    /// replace a claimed id with the one the connection was authenticated as.
    /// </summary>
    public static bool TryRewriteSpeakerId(Span<byte> packet, uint speakerId)
    {
        if (packet.Length < HeaderSize)
            return false;
        if (packet[0] != VoicePacketHeader.CurrentVersion)
            return false;

        BinaryPrimitives.WriteUInt32LittleEndian(packet[4..], speakerId);
        return true;
    }
}

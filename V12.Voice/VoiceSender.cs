namespace V12.Voice;

/// <summary>
/// The transmit half of one conversation: gate, encode, frame.
/// <para>
/// One instance per sender. It is not thread safe; capture runs on the capture
/// thread, so all calls come from there.
/// </para>
/// </summary>
public sealed class VoiceSender : IDisposable
{
    private readonly VoiceSettings _settings;
    private readonly IVoiceEncoder _encoder;
    private readonly VoiceGate _gate;
    private readonly byte[] _payload;

    private ushort _sequence;
    private uint _timestamp;
    private bool _disposed;

    public VoiceSender(VoiceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        _settings = settings.Clone();
        _encoder = VoiceCodecs.CreateEncoder(_settings);
        _gate = new VoiceGate(_settings.GateThresholdDb, _settings.GateHoldFrames);
        _payload = new byte[VoicePacket.MaxPayloadSize];
    }

    public int SampleRate => _settings.SampleRate;
    public int SamplesPerFrame => _settings.SamplesPerFrame;
    public int Channels => _settings.Channels;

    /// <summary>Level of the most recent frame in dBFS, for a talking indicator.</summary>
    public float LastLevelDb { get; private set; } = float.NegativeInfinity;

    /// <summary>Live gate threshold in dBFS.</summary>
    public float GateThresholdDb
    {
        get => _gate.ThresholdDb;
        set => _gate.ThresholdDb = value;
    }

    /// <summary>True when the gate let the most recent frame through.</summary>
    public bool LastFrameTransmitted { get; private set; }

    public long FramesSent { get; private set; }
    public long FramesGated { get; private set; }
    public long BytesSent { get; private set; }

    /// <summary>
    /// Encodes one frame into <paramref name="destination"/>.
    /// Returns the packet length, or 0 when the gate kept the frame off the wire.
    /// </summary>
    public int Encode(ReadOnlySpan<float> pcm, uint speakerId, Span<byte> destination)
    {
        ThrowIfDisposed();

        int required = SamplesPerFrame * Channels;
        if (pcm.Length < required)
            throw new ArgumentException($"A frame needs {required} samples.", nameof(pcm));
        if (destination.Length < VoicePacket.HeaderSize + 1)
            throw new ArgumentException("Destination is too small for a voice packet.", nameof(destination));

        pcm = pcm[..required];

        bool transmit = _gate.Process(pcm, out float level);
        LastLevelDb = level;
        LastFrameTransmitted = transmit;

        // Timestamp advances whether or not the frame is sent, so the receiver can
        // tell "the sender was silent" apart from "the packet was lost".
        uint frameTimestamp = _timestamp;
        _timestamp += (uint)SamplesPerFrame;

        if (!transmit)
        {
            FramesGated++;
            return 0;
        }

        int payloadLength = _encoder.Encode(pcm, _payload);
        if (payloadLength <= 0)
            return 0;

        var header = new VoicePacketHeader(_sequence, speakerId, frameTimestamp);
        int total = VoicePacket.Write(destination, header, _payload.AsSpan(0, payloadLength));

        _sequence++;
        FramesSent++;
        BytesSent += total;
        return total;
    }

    /// <summary>Drops prediction and gate state, for example when a talk key is released.</summary>
    public void Reset()
    {
        _gate.Reset();
        _encoder.Reset();
        LastLevelDb = float.NegativeInfinity;
        LastFrameTransmitted = false;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(VoiceSender));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _encoder.Dispose();
    }
}

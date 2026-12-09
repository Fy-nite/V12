using System.Diagnostics;

namespace V12.Voice;

/// <summary>
/// The receive half of one speaker: jitter buffer plus decoder.
/// <para>
/// <see cref="Push"/> is called from the network thread. <see cref="Read"/> is
/// called once per frame from the playback thread. Those two are the only entry
/// points and they are serialised by the caller's lock, so the class itself makes
/// no threading promises.
/// </para>
/// </summary>
public sealed class VoiceReceiver : IDisposable
{
    private readonly VoiceSettings _settings;
    private readonly IVoiceDecoder _decoder;
    private readonly VoiceJitterBuffer _jitter;
    private bool _disposed;

    private int _starvedFrames;

    public VoiceReceiver(VoiceSettings settings, uint speakerId, Func<long>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        _settings = settings.Clone();
        SpeakerId = speakerId;
        _decoder = VoiceCodecs.CreateDecoder(_settings);
        _jitter = new VoiceJitterBuffer(_settings.JitterCapacity, _settings.JitterGapMilliseconds, clock);
    }

    public uint SpeakerId { get; }
    public int SampleRate => _settings.SampleRate;
    public int SamplesPerFrame => _settings.SamplesPerFrame;
    public int Channels => _settings.Channels;

    public long PacketsReceived { get; private set; }
    public long PacketsLost { get; private set; }
    public long PacketsDropped { get; private set; }
    public long FramesConcealed { get; private set; }
    public long StarvedFrames { get; private set; }

    /// <summary>Timestamp of the most recent successfully decoded frame.</summary>
    public uint LastTimestamp { get; private set; }

    /// <summary>Monotonic tick of the most recent accepted packet, for idle pruning.</summary>
    public long LastActivityTicks { get; private set; }

    /// <summary>True once the buffer has been empty long enough that silence is expected.</summary>
    public bool IsIdle => _starvedFrames >= _settings.SilenceAfterFrames;

    /// <summary>Buffers a packet. Returns false for duplicates and packets that arrived too late.</summary>
    public bool Push(in VoicePacketHeader header, ReadOnlySpan<byte> payload)
    {
        ThrowIfDisposed();

        if (!_jitter.Push(header.Sequence, payload, header.Timestamp))
        {
            PacketsDropped++;
            return false;
        }

        PacketsReceived++;
        LastActivityTicks = Stopwatch.GetTimestamp();
        return true;
    }

    /// <summary>
    /// Fills exactly one frame. Returns 0 when there is nothing to play yet, in which
    /// case the caller should write nothing and let the mixer fall silent.
    /// </summary>
    public int Read(Span<float> destination)
    {
        ThrowIfDisposed();

        int required = SamplesPerFrame * Channels;
        if (destination.Length < required)
            throw new ArgumentException($"A frame needs {required} samples.", nameof(destination));

        if (!_jitter.TryRead(out VoiceFrame frame))
        {
            _starvedFrames++;

            // After a long silence, drop the decoder's prediction state so the next
            // real packet is not extrapolated from audio minutes old.
            if (_starvedFrames == _settings.SilenceAfterFrames)
                _decoder.Reset();

            StarvedFrames++;
            return 0;
        }

        _starvedFrames = 0;

        if (frame.IsLost)
        {
            PacketsLost++;
            FramesConcealed++;
            return _decoder.DecodeLost(destination[..required]);
        }

        if (!frame.HasPayload)
            return 0;

        LastTimestamp = frame.Timestamp;
        return _decoder.Decode(frame.Payload.AsSpan(0, frame.Length), destination[..required]);
    }

    /// <summary>Drops buffered audio, for example when a speaker goes out of range.</summary>
    public void Clear()
    {
        _jitter.Clear();
        _decoder.Reset();
        _starvedFrames = 0;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(VoiceReceiver));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _decoder.Dispose();
    }
}

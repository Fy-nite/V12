namespace V12.Voice;

/// <summary>
/// One voice pipeline configuration. Both ends of a conversation must agree on
/// <see cref="SampleRate"/>, <see cref="Channels"/> and <see cref="FrameMilliseconds"/>:
/// the Opus encoder emits exactly one packet per frame, and the receiver decodes
/// into buffers sized from these values.
/// </summary>
public sealed class VoiceSettings
{
    public const int DefaultSampleRate = 48_000;
    public const int DefaultFrameMilliseconds = 20;
    public const int DefaultBitrate = 24_000;

    /// <summary>Opus accepts 8000, 12000, 16000, 24000 and 48000.</summary>
    public int SampleRate { get; set; } = DefaultSampleRate;

    /// <summary>Opus channels. Voice is mono; the mixer pans it.</summary>
    public int Channels { get; set; } = 1;

    /// <summary>
    /// Frame length in milliseconds. Opus allows 2.5, 5, 10, 20, 40, 60; 20 is the
    /// usual trade-off between packet rate and latency.
    /// </summary>
    public int FrameMilliseconds { get; set; } = DefaultFrameMilliseconds;

    /// <summary>Target bitrate in bits per second.</summary>
    public int Bitrate { get; set; } = DefaultBitrate;

    /// <summary>Encoder complexity, 0 to 10. Higher is better and costs more CPU.</summary>
    public int Complexity { get; set; } = 5;

    /// <summary>Ask Opus to embed a redundant low-bitrate copy of the previous frame.</summary>
    public bool ForwardErrorCorrection { get; set; } = true;

    /// <summary>Loss estimate passed to the encoder so it tunes FEC/bitrate.</summary>
    public int ExpectedPacketLossPercent { get; set; } = 10;

    /// <summary>Voice activity gate threshold in dBFS. Frames below it are not sent.</summary>
    public float GateThresholdDb { get; set; } = -50f;

    /// <summary>Frames the gate stays open after the level drops, to avoid chopping words.</summary>
    public int GateHoldFrames { get; set; } = 3;

    /// <summary>Reordering window before a missing packet is declared lost.</summary>
    public int JitterGapMilliseconds { get; set; } = 40;

    /// <summary>Hard cap on buffered packets, so a burst cannot add unbounded latency.</summary>
    public int JitterCapacity { get; set; } = 16;

    /// <summary>Samples per frame per channel.</summary>
    public int SamplesPerFrame => SampleRate * FrameMilliseconds / 1000;

    /// <summary>Interleaved samples per frame across all channels.</summary>
    public int InterleavedSamplesPerFrame => SamplesPerFrame * Channels;

    /// <summary>Roughly how long the buffer has to be starved before it reports silence.</summary>
    public int SilenceAfterFrames { get; set; } = 25;

    public void Validate()
    {
        if (SampleRate is not (8000 or 12000 or 16000 or 24000 or 48000))
            throw new ArgumentOutOfRangeException(nameof(SampleRate), SampleRate,
                "Opus supports 8000, 12000, 16000, 24000 and 48000 Hz.");

        if (Channels is < 1 or > 2)
            throw new ArgumentOutOfRangeException(nameof(Channels), Channels,
                "Voice supports one or two channels.");

        if (FrameMilliseconds is not (10 or 20 or 40 or 60))
            throw new ArgumentOutOfRangeException(nameof(FrameMilliseconds), FrameMilliseconds,
                "Voice supports 10, 20, 40 and 60 ms frames.");

        if (Bitrate < 4000 || Bitrate > 128_000)
            throw new ArgumentOutOfRangeException(nameof(Bitrate), Bitrate,
                "Bitrate must be between 4000 and 128000 bits per second.");

        if (JitterCapacity < 1)
            throw new ArgumentOutOfRangeException(nameof(JitterCapacity), JitterCapacity,
                "The jitter capacity must be at least one packet.");
    }

    internal VoiceSettings Clone() => (VoiceSettings)MemberwiseClone();
}

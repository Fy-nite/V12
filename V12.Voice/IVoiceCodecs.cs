namespace V12.Voice;

/// <summary>Turns one frame of mono floating-point PCM into one Opus packet.</summary>
public interface IVoiceEncoder : IDisposable
{
    int SamplesPerFrame { get; }
    int Channels { get; }

    /// <summary>Encodes exactly <see cref="SamplesPerFrame"/> frames. Returns the byte count written.</summary>
    int Encode(ReadOnlySpan<float> pcm, Span<byte> destination);

    /// <summary>Forgets prediction state, for example after a long pause.</summary>
    void Reset();
}

/// <summary>Turns one Opus packet back into floating-point PCM.</summary>
public interface IVoiceDecoder : IDisposable
{
    int SamplesPerFrame { get; }
    int Channels { get; }

    /// <summary>Decodes one packet. Returns the frames written.</summary>
    int Decode(ReadOnlySpan<byte> packet, Span<float> pcm);

    /// <summary>
    /// Conceals a packet that never arrived. Opus extrapolates from its last good
    /// frame, which sounds far better than silence in the middle of a word.
    /// </summary>
    int DecodeLost(Span<float> pcm);

    void Reset();
}

/// <summary>Creates the codec pair for a conversation.</summary>
public static class VoiceCodecs
{
    public static IVoiceEncoder CreateEncoder(VoiceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        return new OpusVoiceEncoder(settings);
    }

    public static IVoiceDecoder CreateDecoder(VoiceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        return new OpusVoiceDecoder(settings);
    }
}

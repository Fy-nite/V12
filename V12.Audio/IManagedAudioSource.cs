namespace V12.Audio;

/// <summary>
/// A producer-side, managed audio source. The graph calls <see cref="Render"/> on its
/// audio thread, so implementations must be real-time safe: no allocations, locks,
/// logging or game/engine calls inside Render.
///
/// The buffer is interleaved float PCM in the engine's channel layout, nominally
/// -1..1. A source does not apply its own gain/pan/bus; the graph owns those so the
/// mixer has one consistent control surface.
/// </summary>
public interface IManagedAudioSource
{
    /// <summary>Native bus name this source feeds. Empty means the master bus.</summary>
    string Bus { get; }

    /// <summary>Linear source gain before the bus stage.</summary>
    float Gain { get; }

    /// <summary>Stereo pan, -1 left to +1 right.</summary>
    float Pan { get; }

    /// <summary>True while the source should render audio.</summary>
    bool IsPlaying { get; }

    /// <summary>Prepares the source for a format. Called off the audio thread.</summary>
    void Configure(int sampleRate, int channels);

    /// <summary>Renders interleaved samples in place. Called on the audio thread.</summary>
    void Render(Span<float> interleaved, int frames);

    /// <summary>Clears source state such as oscillators, samplers or envelopes.</summary>
    void Reset();
}

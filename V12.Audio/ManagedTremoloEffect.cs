namespace V12.Audio;

/// <summary>Amplitude modulation effect. The chain slot provides dry/wet mix.</summary>
public sealed class ManagedTremoloEffect : IManagedEffect, IManagedAudioEffectControl
{
    private static readonly ManagedAudioParameterInfo[] Schema =
    {
        new("Rate", 0.1f, 20f, 5f, "Rate (Hz)"),
        new("Depth", 0f, 1f, 0.5f),
    };

    private int _sampleRate = 48000;
    private int _channels = 2;
    private float _rateHz = 5f;
    private float _depth = 0.5f;
    private float _phase;

    public string DisplayName => "Tremolo";
    public IReadOnlyList<ManagedAudioParameterInfo> Parameters => Schema;

    public void Initialize(int sampleRate, int channels)
    {
        _sampleRate = Math.Max(1, sampleRate);
        _channels = Math.Max(1, channels);
        _phase = 0f;
    }

    public void Process(Span<float> interleaved, int frames)
    {
        if (frames <= 0 || _channels <= 0) return;

        float step = 2f * MathF.PI * _rateHz / _sampleRate;
        for (int frame = 0; frame < frames; frame++)
        {
            float gain = 1f - _depth * (0.5f + 0.5f * MathF.Sin(_phase));
            int at = frame * _channels;
            for (int c = 0; c < _channels; c++)
                interleaved[at + c] *= gain;

            _phase += step;
            if (_phase >= 2f * MathF.PI)
                _phase -= 2f * MathF.PI;
        }
    }

    public void Reset() => _phase = 0f;

    public void SetParameter(string name, float value)
    {
        if (string.Equals(name, "Rate", StringComparison.OrdinalIgnoreCase))
            _rateHz = Math.Clamp(value, 0.1f, 20f);
        else if (string.Equals(name, "Depth", StringComparison.OrdinalIgnoreCase))
            _depth = Math.Clamp(value, 0f, 1f);
    }

    public float GetParameter(string name) => name switch
    {
        "Rate" => _rateHz,
        "Depth" => _depth,
        _ => 0f,
    };

    public void Dispose()
    {
    }
}

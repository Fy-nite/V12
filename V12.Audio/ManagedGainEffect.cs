namespace V12.Audio;

/// <summary>Simple trim/gain managed effect. Gain is linear, 0..4.</summary>
public sealed class ManagedGainEffect : IManagedEffect, IManagedAudioEffectControl
{
    private static readonly ManagedAudioParameterInfo[] Schema =
    {
        new("Gain", 0f, 4f, 1f),
    };

    private float _gain = 1f;
    private int _channels = 2;

    public string DisplayName => "Gain";
    public IReadOnlyList<ManagedAudioParameterInfo> Parameters => Schema;

    public void Initialize(int sampleRate, int channels)
    {
        _channels = Math.Max(1, channels);
    }

    public void Process(Span<float> interleaved, int frames)
    {
        if (frames <= 0) return;
        int samples = Math.Min(interleaved.Length, frames * _channels);
        for (int i = 0; i < samples; i++)
            interleaved[i] *= _gain;
    }

    public void Reset()
    {
    }

    public void SetParameter(string name, float value)
    {
        if (string.Equals(name, "Gain", StringComparison.OrdinalIgnoreCase))
            _gain = Math.Clamp(value, 0f, 4f);
    }

    public float GetParameter(string name)
        => string.Equals(name, "Gain", StringComparison.OrdinalIgnoreCase) ? _gain : 0f;

    public void Dispose()
    {
    }
}

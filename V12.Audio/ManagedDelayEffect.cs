namespace V12.Audio;

/// <summary>
/// Wet-only feedback delay. The chain slot's Mix blends it with the dry signal.
/// The delay line is allocated once at the maximum delay length.
/// </summary>
public sealed class ManagedDelayEffect : IManagedEffect, IManagedAudioEffectControl
{
    private const float MaxDelayMs = 2000f;

    private static readonly ManagedAudioParameterInfo[] Schema =
    {
        new("Delay", 1f, MaxDelayMs, 250f, "Delay (ms)"),
        new("Feedback", 0f, 0.95f, 0.35f),
    };

    private int _sampleRate = 48000;
    private int _channels = 2;
    private int _lineFrames;
    private int _write;
    private float[] _line = Array.Empty<float>();
    private float _delayMs = 250f;
    private float _feedback = 0.35f;

    public string DisplayName => "Delay";
    public IReadOnlyList<ManagedAudioParameterInfo> Parameters => Schema;

    public void Initialize(int sampleRate, int channels)
    {
        _sampleRate = Math.Max(1000, sampleRate);
        _channels = Math.Max(1, channels);
        _lineFrames = Math.Max(2, (int)(MaxDelayMs * _sampleRate / 1000f) + 1);
        _line = new float[_lineFrames * _channels];
        _write = 0;
    }

    public void Process(Span<float> interleaved, int frames)
    {
        if (frames <= 0 || _channels <= 0 || _line.Length == 0) return;

        int delayFrames = Math.Clamp(
            (int)MathF.Round(_delayMs * _sampleRate / 1000f), 1, _lineFrames - 1);
        int samples = Math.Min(interleaved.Length, frames * _channels);

        for (int i = 0; i < samples; i += _channels)
        {
            int read = _write - delayFrames;
            if (read < 0) read += _lineFrames;

            for (int c = 0; c < _channels; c++)
            {
                float delayed = _line[read * _channels + c];
                _line[_write * _channels + c] =
                    interleaved[i + c] + delayed * _feedback;
                interleaved[i + c] = delayed;
            }

            _write++;
            if (_write >= _lineFrames) _write = 0;
        }
    }

    public void Reset()
    {
        Array.Clear(_line);
        _write = 0;
    }

    public void SetParameter(string name, float value)
    {
        if (string.Equals(name, "Delay", StringComparison.OrdinalIgnoreCase))
            _delayMs = Math.Clamp(value, 1f, MaxDelayMs);
        else if (string.Equals(name, "Feedback", StringComparison.OrdinalIgnoreCase))
            _feedback = Math.Clamp(value, 0f, 0.95f);
    }

    public float GetParameter(string name) => name switch
    {
        "Delay" => _delayMs,
        "Feedback" => _feedback,
        _ => 0f,
    };

    public void Dispose()
    {
        _line = Array.Empty<float>();
    }
}

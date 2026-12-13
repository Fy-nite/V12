namespace V12.Audio;

/// <summary>
/// Second-order (biquad) low-pass filter with a resonance control. Coefficients are
/// rebuilt when a parameter changes; the audio thread only runs the difference
/// equation.
/// </summary>
public sealed class ManagedLowPassEffect : IManagedEffect, IManagedAudioEffectControl
{
    private static readonly ManagedAudioParameterInfo[] Schema =
    {
        new("Cutoff", 20f, 20000f, 8000f, "Cutoff (Hz)"),
        new("Resonance", 0.1f, 10f, 0.707f, "Q"),
    };

    private int _sampleRate = 48000;
    private int _channels = 2;
    private float _cutoff = 8000f;
    private float _q = 0.707f;
    private bool _dirty = true;

    private float _b0, _b1, _b2, _a1, _a2;
    private float[] _x1 = Array.Empty<float>();
    private float[] _x2 = Array.Empty<float>();
    private float[] _y1 = Array.Empty<float>();
    private float[] _y2 = Array.Empty<float>();

    public string DisplayName => "Low-pass";
    public IReadOnlyList<ManagedAudioParameterInfo> Parameters => Schema;

    public void Initialize(int sampleRate, int channels)
    {
        _sampleRate = Math.Max(1000, sampleRate);
        _channels = Math.Max(1, channels);
        _x1 = new float[_channels];
        _x2 = new float[_channels];
        _y1 = new float[_channels];
        _y2 = new float[_channels];
        _dirty = true;
    }

    public void Process(Span<float> interleaved, int frames)
    {
        if (frames <= 0 || _channels <= 0) return;

        if (_dirty)
        {
            RebuildCoefficients();
            _dirty = false;
        }

        int samples = frames * _channels;
        if (samples > interleaved.Length) samples = interleaved.Length - (interleaved.Length % _channels);

        for (int i = 0; i < samples; i += _channels)
        {
            for (int c = 0; c < _channels; c++)
            {
                float x = interleaved[i + c];
                float y = _b0 * x + _b1 * _x1[c] + _b2 * _x2[c] - _a1 * _y1[c] - _a2 * _y2[c];
                _x2[c] = _x1[c];
                _x1[c] = x;
                _y2[c] = _y1[c];
                _y1[c] = y;
                interleaved[i + c] = y;
            }
        }
    }

    private void RebuildCoefficients()
    {
        double nyquist = _sampleRate * 0.5;
        double cutoff = Math.Clamp(_cutoff, 20.0, nyquist * 0.98);
        double q = Math.Clamp(_q, 0.1, 10.0);
        double w0 = 2.0 * Math.PI * cutoff / _sampleRate;
        double cosW = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2.0 * q);

        double b0 = (1.0 - cosW) * 0.5;
        double b1 = 1.0 - cosW;
        double b2 = b0;
        double a0 = 1.0 + alpha;
        double a1 = -2.0 * cosW;
        double a2 = 1.0 - alpha;

        _b0 = (float)(b0 / a0);
        _b1 = (float)(b1 / a0);
        _b2 = (float)(b2 / a0);
        _a1 = (float)(a1 / a0);
        _a2 = (float)(a2 / a0);
    }

    public void Reset()
    {
        Array.Clear(_x1);
        Array.Clear(_x2);
        Array.Clear(_y1);
        Array.Clear(_y2);
    }

    public void SetParameter(string name, float value)
    {
        if (string.Equals(name, "Cutoff", StringComparison.OrdinalIgnoreCase))
        {
            _cutoff = Math.Clamp(value, 20f, 20000f);
            _dirty = true;
        }
        else if (string.Equals(name, "Resonance", StringComparison.OrdinalIgnoreCase))
        {
            _q = Math.Clamp(value, 0.1f, 10f);
            _dirty = true;
        }
    }

    public float GetParameter(string name) => name switch
    {
        "Cutoff" => _cutoff,
        "Resonance" => _q,
        _ => 0f,
    };

    public void Dispose()
    {
    }
}

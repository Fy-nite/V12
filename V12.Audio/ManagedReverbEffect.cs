namespace V12.Audio;

/// <summary>
/// Small Schroeder/Freeverb-style reverb: four damped comb filters followed by two
/// all-pass filters per channel. Wet-only; the chain slot's Mix controls the blend.
/// </summary>
public sealed class ManagedReverbEffect : IManagedEffect, IManagedAudioEffectControl
{
    private static readonly ManagedAudioParameterInfo[] Schema =
    {
        new("RoomSize", 0f, 1f, 0.72f, "Room size"),
        new("Damping", 0f, 1f, 0.45f),
        new("Wet", 0f, 2f, 1f, "Wet gain"),
    };

    private static readonly int[] CombLengths = { 1116, 1188, 1277, 1356 };
    private static readonly int[] AllPassLengths = { 556, 441 };
    private const int StereoSpread = 23;

    private int _sampleRate = 48000;
    private int _channels = 2;
    private float _roomSize = 0.72f;
    private float _damping = 0.45f;
    private float _wet = 1f;

    private Comb[][] _combs = Array.Empty<Comb[]>();
    private AllPass[][] _allPasses = Array.Empty<AllPass[]>();

    public string DisplayName => "Reverb";
    public IReadOnlyList<ManagedAudioParameterInfo> Parameters => Schema;

    public void Initialize(int sampleRate, int channels)
    {
        _sampleRate = Math.Max(1000, sampleRate);
        _channels = Math.Max(1, channels);

        _combs = new Comb[_channels][];
        _allPasses = new AllPass[_channels][];

        for (int c = 0; c < _channels; c++)
        {
            int spread = c == 0 ? 0 : StereoSpread;
            _combs[c] = new Comb[CombLengths.Length];
            for (int i = 0; i < CombLengths.Length; i++)
                _combs[c][i] = new Comb(Scale(CombLengths[i] + spread));

            _allPasses[c] = new AllPass[AllPassLengths.Length];
            for (int i = 0; i < AllPassLengths.Length; i++)
                _allPasses[c][i] = new AllPass(Scale(AllPassLengths[i] + spread));
        }

        UpdateCoefficients();
        Reset();
    }

    private int Scale(int length)
        => Math.Max(1, (int)MathF.Round(length * (float)_sampleRate / 44100f));

    public void Process(Span<float> interleaved, int frames)
    {
        if (frames <= 0 || _channels <= 0 || _combs.Length == 0) return;

        UpdateCoefficients();
        int samples = Math.Min(interleaved.Length, frames * _channels);

        for (int i = 0; i < samples; i += _channels)
        {
            for (int c = 0; c < _channels; c++)
            {
                float input = interleaved[i + c] * 0.015f;
                float output = 0f;

                for (int comb = 0; comb < _combs[c].Length; comb++)
                    output += _combs[c][comb].Process(input);

                for (int ap = 0; ap < _allPasses[c].Length; ap++)
                    output = _allPasses[c][ap].Process(output);

                interleaved[i + c] = output * 3f * _wet;
            }
        }
    }

    private void UpdateCoefficients()
    {
        float feedback = 0.70f + Math.Clamp(_roomSize, 0f, 1f) * 0.28f;
        float damp = Math.Clamp(_damping, 0f, 1f) * 0.4f;

        foreach (var channel in _combs)
        {
            foreach (var comb in channel)
            {
                comb.Feedback = feedback;
                comb.Damping = damp;
            }
        }

        foreach (var channel in _allPasses)
        {
            foreach (var pass in channel)
                pass.Feedback = 0.5f;
        }
    }

    public void Reset()
    {
        foreach (var channel in _combs)
            foreach (var comb in channel)
                comb.Reset();

        foreach (var channel in _allPasses)
            foreach (var pass in channel)
                pass.Reset();
    }

    public void SetParameter(string name, float value)
    {
        if (string.Equals(name, "RoomSize", StringComparison.OrdinalIgnoreCase))
            _roomSize = Math.Clamp(value, 0f, 1f);
        else if (string.Equals(name, "Damping", StringComparison.OrdinalIgnoreCase))
            _damping = Math.Clamp(value, 0f, 1f);
        else if (string.Equals(name, "Wet", StringComparison.OrdinalIgnoreCase))
            _wet = Math.Clamp(value, 0f, 2f);
    }

    public float GetParameter(string name) => name switch
    {
        "RoomSize" => _roomSize,
        "Damping" => _damping,
        "Wet" => _wet,
        _ => 0f,
    };

    public void Dispose()
    {
        _combs = Array.Empty<Comb[]>();
        _allPasses = Array.Empty<AllPass[]>();
    }

    private sealed class Comb
    {
        private readonly float[] _buffer;
        private int _index;
        private float _filterStore;

        public Comb(int size)
        {
            _buffer = new float[Math.Max(1, size)];
        }

        public float Feedback = 0.8f;
        public float Damping = 0.2f;

        public float Process(float input)
        {
            float output = _buffer[_index];
            _filterStore = output * (1f - Damping) + _filterStore * Damping;
            _buffer[_index] = input + _filterStore * Feedback;

            if (++_index >= _buffer.Length)
                _index = 0;

            return output;
        }

        public void Reset()
        {
            Array.Clear(_buffer);
            _index = 0;
            _filterStore = 0f;
        }
    }

    private sealed class AllPass
    {
        private readonly float[] _buffer;
        private int _index;

        public AllPass(int size)
        {
            _buffer = new float[Math.Max(1, size)];
        }

        public float Feedback = 0.5f;

        public float Process(float input)
        {
            float buffered = _buffer[_index];
            float output = -input + buffered;
            _buffer[_index] = input + buffered * Feedback;

            if (++_index >= _buffer.Length)
                _index = 0;

            return output;
        }

        public void Reset()
        {
            Array.Clear(_buffer);
            _index = 0;
        }
    }
}

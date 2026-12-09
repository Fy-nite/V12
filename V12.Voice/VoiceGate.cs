namespace V12.Voice;

/// <summary>
/// Voice activity gate. Without echo cancellation a game should not transmit an
/// idle microphone forever, and most headsets mute their own output anyway; a gate
/// keeps silence off the wire and lets the receiver stay quiet.
/// <para>
/// The gate opens on a frame above the threshold and stays open for a short hold
/// period afterwards, so the tail of a word is not clipped when the level dips.
/// </para>
/// </summary>
public sealed class VoiceGate
{
    private readonly int _holdFrames;
    private int _hold;
    private float _thresholdDb;

    public VoiceGate(float thresholdDb = -50f, int holdFrames = 3)
    {
        if (float.IsNaN(thresholdDb))
            throw new ArgumentOutOfRangeException(nameof(thresholdDb));

        _thresholdDb = thresholdDb;
        _holdFrames = Math.Max(0, holdFrames);
    }

    /// <summary>
    /// Threshold in dBFS. Mutable so a settings slider can change it live; a single
    /// float write/read is atomic enough for the capture thread.
    /// </summary>
    public float ThresholdDb
    {
        get => _thresholdDb;
        set
        {
            if (!float.IsNaN(value))
                _thresholdDb = value;
        }
    }

    public bool IsOpen => _hold > 0;

    /// <summary>
    /// Measures a frame and returns whether it should be transmitted. Also reports
    /// the frame level in dBFS so callers can drive a meter.
    /// </summary>
    public bool Process(ReadOnlySpan<float> frame, out float levelDb)
    {
        levelDb = ComputeLevelDb(frame);

        if (levelDb >= _thresholdDb)
        {
            _hold = _holdFrames;
            return true;
        }

        if (_hold > 0)
        {
            _hold--;
            return true;
        }

        return false;
    }

    public void Reset() => _hold = 0;

    /// <summary>Root-mean-square level in dBFS. Silence reports <see cref="float.NegativeInfinity"/>.</summary>
    public static float ComputeLevelDb(ReadOnlySpan<float> frame)
    {
        if (frame.IsEmpty)
            return float.NegativeInfinity;

        double sum = 0;
        for (int i = 0; i < frame.Length; i++)
            sum += (double)frame[i] * frame[i];

        double rms = Math.Sqrt(sum / frame.Length);
        if (rms <= 1e-7)
            return float.NegativeInfinity;

        return (float)(20.0 * Math.Log10(rms));
    }
}

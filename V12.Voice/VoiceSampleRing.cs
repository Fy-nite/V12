namespace V12.Voice;

/// <summary>
/// Fixed-capacity mono sample ring. Capture delivers samples in whatever chunk the
/// device hands over, which is rarely exactly one Opus frame; this decouples the
/// two so the encoder always sees a full frame.
/// <para>
/// Single producer and single consumer only. It is not lock protected by design.
/// </para>
/// </summary>
public sealed class VoiceSampleRing
{
    private readonly float[] _buffer;
    private int _read;
    private int _write;
    private int _count;

    public VoiceSampleRing(int capacitySamples)
    {
        if (capacitySamples < 1)
            throw new ArgumentOutOfRangeException(nameof(capacitySamples));
        _buffer = new float[capacitySamples];
    }

    public int Capacity => _buffer.Length;
    public int Count => _count;
    public int Free => _buffer.Length - _count;

    /// <summary>Appends samples. Returns how many fit, dropping the excess.</summary>
    public int Write(ReadOnlySpan<float> samples)
    {
        int toWrite = Math.Min(samples.Length, Free);
        for (int i = 0; i < toWrite; i++)
        {
            _buffer[_write] = samples[i];
            _write = (_write + 1) % _buffer.Length;
        }
        _count += toWrite;
        return toWrite;
    }

    /// <summary>Reads up to <paramref name="destination"/>.Length samples. Returns the count read.</summary>
    public int Read(Span<float> destination)
    {
        int toRead = Math.Min(destination.Length, _count);
        for (int i = 0; i < toRead; i++)
        {
            destination[i] = _buffer[_read];
            _read = (_read + 1) % _buffer.Length;
        }
        _count -= toRead;
        return toRead;
    }

    public void Clear()
    {
        _read = 0;
        _write = 0;
        _count = 0;
    }
}

using System.Diagnostics;

namespace V12.Audio;

/// <summary>
/// Silent capture stream for headless runs and tests. It produces zeros at the
/// requested rate, paced to wall-clock time so a consumer that polls in a loop sees
/// the same cadence a real device would. Without the pacing a capture pump would
/// run flat out and encode silence as fast as the CPU allows.
/// </summary>
public sealed class NullAudioCapture : IAudioCapture
{
    private readonly int _sampleRate;
    private readonly int _channels;
    private long _framesRead;
    private long _startedTicks;

    public NullAudioCapture(int sampleRate = 48_000, int channels = 1)
    {
        _sampleRate = Math.Max(1, sampleRate);
        _channels = Math.Max(1, channels);
    }

    public int SampleRate => _sampleRate;
    public int Channels => _channels;
    public bool IsRunning { get; private set; }
    public ulong DroppedFrames => 0;

    /// <summary>Total frames handed to callers. Lets a test assert the pump ran.</summary>
    public long FramesRead => _framesRead;

    public void Start()
    {
        IsRunning = true;
        _startedTicks = Stopwatch.GetTimestamp();
        _framesRead = 0;
    }

    public void Stop() => IsRunning = false;

    public int Read(Span<float> destination)
    {
        if (!IsRunning || destination.IsEmpty)
            return 0;

        long elapsedTicks = Stopwatch.GetTimestamp() - _startedTicks;
        long available = (long)(elapsedTicks / (double)Stopwatch.Frequency * _sampleRate) - _framesRead;
        if (available <= 0)
            return 0;

        int requestedFrames = destination.Length / _channels;
        int frames = (int)Math.Min(requestedFrames, available);
        if (frames <= 0)
            return 0;

        int samples = frames * _channels;
        destination[..samples].Clear();
        _framesRead += frames;
        return samples;
    }

    public void Dispose() => IsRunning = false;
}

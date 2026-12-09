using Ownaudio.Safe;

namespace V12.Audio.OwnAudio;

/// <summary>
/// Capture stream over OwnAudioSharp's buffered input stream. The native side keeps
/// a ring of device samples; <see cref="Read"/> drains whatever is available, so the
/// voice pump never blocks the audio callback.
/// </summary>
internal sealed class OwnAudioCapture : IAudioCapture
{
    private readonly AudioInputStream _stream;
    private bool _disposed;

    internal OwnAudioCapture(AudioInputStream stream, int sampleRate, int channels)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        SampleRate = sampleRate;
        Channels = Math.Max(1, channels);
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public bool IsRunning { get; private set; }
    public ulong DroppedFrames => _stream.DroppedFrames;

    public void Start()
    {
        ThrowIfDisposed();
        _stream.Play();
        IsRunning = true;
    }

    public void Stop()
    {
        if (_disposed)
            return;
        IsRunning = false;
        try { _stream.Pause(); } catch { }
    }

    public int Read(Span<float> destination)
    {
        if (_disposed || !IsRunning || destination.IsEmpty)
            return 0;

        return _stream.Read(destination);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(OwnAudioCapture));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        IsRunning = false;
        try { _stream.Dispose(); } catch { }
    }
}

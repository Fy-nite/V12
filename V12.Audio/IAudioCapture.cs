namespace V12.Audio;

/// <summary>
/// A capture stream: interleaved floating-point samples from an input device.
/// <para>
/// This is deliberately separate from <see cref="AudioChannelKind.Input"/>. An input
/// <em>channel</em> is a mixer strip that monitors the microphone through the output,
/// which is what you want for a DAW. Voice chat needs the raw stream instead, so it
/// can encode and send it without hearing itself.
/// </para>
/// <para>
/// <see cref="Read"/> is called from the caller's capture thread. Implementations
/// must not block indefinitely when no samples are buffered; return 0 instead.
/// </para>
/// </summary>
public interface IAudioCapture : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    bool IsRunning { get; }

    /// <summary>Frames the device dropped because the consumer fell behind.</summary>
    ulong DroppedFrames { get; }

    /// <summary>Opens the device and starts filling the ring. Throws when the device cannot start.</summary>
    void Start();

    void Stop();

    /// <summary>
    /// Copies available interleaved samples into <paramref name="destination"/> and
    /// returns the count copied. Returns 0 when nothing is buffered yet.
    /// </summary>
    int Read(Span<float> destination);
}

/// <summary>How to open a capture stream.</summary>
public struct AudioCaptureDesc
{
    /// <summary>Input device name, or null for the default.</summary>
    public string? DeviceName;

    /// <summary>Sample rate to request. 0 follows the engine's output rate.</summary>
    public int SampleRate;

    /// <summary>Capture channels to request. 0 asks the device for one.</summary>
    public int Channels;

    /// <summary>Device buffer in frames. 0 uses the engine's buffer size.</summary>
    public int BufferFrames;

    public static AudioCaptureDesc Default => new()
    {
        DeviceName = null,
        SampleRate = 0,
        Channels = 1,
        BufferFrames = 0,
    };
}

/// <summary>
/// Implemented by an audio backend that can hand out a capture stream. Kept off
/// <see cref="IAudioEngine"/> so a backend that only plays audio keeps compiling.
/// </summary>
public interface IAudioCaptureProvider
{
    /// <summary>
    /// Opens a capture stream. The caller owns it and must dispose it.
    /// Throws <see cref="AudioEngineException"/> when input was not enabled or no
    /// usable input device exists.
    /// </summary>
    IAudioCapture OpenCapture(in AudioCaptureDesc desc);
}

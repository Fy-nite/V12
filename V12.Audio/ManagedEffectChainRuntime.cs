namespace V12.Audio;

/// <summary>
/// One instantiated managed effect in a runtime chain. The chain owns the effect.
/// </summary>
public sealed class ManagedEffectSlot : IDisposable
{
    public ManagedEffectSlot(IManagedEffect effect, bool enabled = true, float mix = 1f)
    {
        Effect = effect ?? throw new ArgumentNullException(nameof(effect));
        Enabled = enabled;
        Mix = Math.Clamp(mix, 0f, 1f);
    }

    public IManagedEffect Effect { get; }
    public bool Enabled { get; set; }
    public float Mix { get; set; }

    public void Dispose()
    {
        try { Effect.Dispose(); } catch { }
    }
}

/// <summary>
/// A fixed-block managed effect chain with per-slot bypass and dry/wet mix.
///
/// The graph builds this on the game thread and the audio thread only calls
/// <see cref="Process"/> and <see cref="Reset"/>. Do not mutate the slot list while
/// the graph is processing it.
/// </summary>
public sealed class ManagedEffectChainRuntime : IDisposable
{
    private readonly List<ManagedEffectSlot> _slots = new();
    private float[]? _dry;
    private int _sampleRate;
    private int _channels;
    private int _maxFrames;
    private bool _disposed;

    public IReadOnlyList<ManagedEffectSlot> Slots => _slots;
    public int SampleRate => _sampleRate;
    public int Channels => _channels;

    public void Configure(int sampleRate, int channels, int maxFrames)
    {
        ThrowIfDisposed();
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (maxFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrames));

        _sampleRate = sampleRate;
        _channels = channels;
        _maxFrames = maxFrames;
        _dry = new float[maxFrames * channels];

        foreach (var slot in _slots)
            slot.Effect.Initialize(sampleRate, channels);
    }

    public void Add(ManagedEffectSlot slot)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(slot);
        if (_sampleRate <= 0 || _channels <= 0)
            throw new InvalidOperationException("Configure the managed effect chain before adding slots.");

        slot.Effect.Initialize(_sampleRate, _channels);
        _slots.Add(slot);
    }

    public void Process(Span<float> interleaved, int frames)
    {
        if (_disposed || frames <= 0 || interleaved.IsEmpty || _slots.Count == 0)
            return;
        if (_channels <= 0 || _dry == null)
            throw new InvalidOperationException("The managed effect chain has not been configured.");

        int remaining = frames;
        int offset = 0;
        while (remaining > 0)
        {
            int block = Math.Min(remaining, _maxFrames);
            ProcessBlock(interleaved.Slice(offset * _channels, block * _channels), block);
            offset += block;
            remaining -= block;
        }
    }

    private void ProcessBlock(Span<float> block, int frames)
    {
        int sampleCount = frames * _channels;

        foreach (var slot in _slots)
        {
            if (!slot.Enabled || slot.Mix <= 0.0001f)
                continue;

            if (slot.Mix >= 0.9999f)
            {
                slot.Effect.Process(block, frames);
                continue;
            }

            var dry = _dry.AsSpan(0, sampleCount);
            block.CopyTo(dry);
            slot.Effect.Process(block, frames);

            float dryGain = 1f - slot.Mix;
            float wetGain = slot.Mix;
            for (int i = 0; i < sampleCount; i++)
                block[i] = dry[i] * dryGain + block[i] * wetGain;
        }
    }

    public void Reset()
    {
        if (_disposed) return;
        foreach (var slot in _slots)
            slot.Effect.Reset();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var slot in _slots)
            slot.Dispose();
        _slots.Clear();
        _dry = null;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ManagedEffectChainRuntime));
    }
}

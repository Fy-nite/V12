using System.Diagnostics;
using V12.Voice.Tracing;

namespace V12.Voice;

/// <summary>One frame handed to the decoder: either a real packet or a declared loss.</summary>
public readonly struct VoiceFrame
{
    public VoiceFrame(byte[]? payload, int length, uint timestamp, bool isLost)
    {
        Payload = payload;
        Length = length;
        Timestamp = timestamp;
        IsLost = isLost;
    }

    public byte[]? Payload { get; }
    public int Length { get; }
    public uint Timestamp { get; }

    /// <summary>True when the packet never arrived and the decoder should conceal it.</summary>
    public bool IsLost { get; }

    public bool HasPayload => Payload is not null && Length > 0;
}

/// <summary>
/// Reorders voice packets and decides when a missing one is lost.
/// <para>
/// The buffer never sleeps and never reads a clock on its own unless asked, so it is
/// fully testable. <see cref="TryRead"/> is meant to be called exactly once per
/// frame interval; between calls the buffer is fed by the network thread.
/// </para>
/// <para>
/// Sequence numbers are 16 bit and wrap. They are unwrapped against the next
/// sequence to play, so a wrapped counter keeps working for days. A jump larger
/// than the buffer capacity is treated as a discontinuity (a peer joined, paused, or
/// its encoder restarted) and the buffer resynchronises instead of concealing
/// thousands of frames.
/// </para>
/// </summary>
public sealed class VoiceJitterBuffer
{
    private readonly struct Entry
    {
        public Entry(byte[] payload, int length, uint timestamp)
        {
            Payload = payload;
            Length = length;
            Timestamp = timestamp;
        }

        public byte[] Payload { get; }
        public int Length { get; }
        public uint Timestamp { get; }
    }

    private readonly Dictionary<long, Entry> _packets = new();
    private readonly int _capacity;
    private readonly int _gapTimeoutMs;
    private readonly Func<long> _clock;

    private long _nextSequence;
    private long _highestSequence;
    private bool _started;
    private long _gapSinceMs = -1;

    public VoiceJitterBuffer(int capacity = 16, int gapTimeoutMs = 40, Func<long>? clock = null)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        if (gapTimeoutMs < 0)
            throw new ArgumentOutOfRangeException(nameof(gapTimeoutMs));

        _capacity = capacity;
        _gapTimeoutMs = gapTimeoutMs;
        _clock = clock ?? DefaultClock;
    }

    public int Count => _packets.Count;
    public long NextSequence => _nextSequence;
    public long HighestSequence => _highestSequence;

    private static long DefaultClock() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    /// <summary>
    /// Buffers a packet. Returns false when it is a duplicate, arrived too late to
    /// play in order, or was rejected as a discontinuity.
    /// </summary>
    public bool Push(ushort sequence, ReadOnlySpan<byte> payload, uint timestamp)
    {
        using var _zone = V12Trace.BeginZone("Voice.Jitter.Push", V12Trace.Colors.Audio);

        if (!_started)
        {
            _started = true;
            _nextSequence = sequence;
            _highestSequence = sequence;
        }

        long unwrapped = Unwrap(sequence);

        // A gap wider than the whole buffer is not something to conceal frame by
        // frame: the sender restarted or resumed after silence. Jump forward.
        if (unwrapped - _nextSequence > _capacity)
        {
            _packets.Clear();
            _nextSequence = unwrapped;
            _highestSequence = unwrapped;
            _gapSinceMs = -1;
        }

        if (unwrapped < _nextSequence)
            return false;

        if (_packets.ContainsKey(unwrapped))
            return false;

        _packets[unwrapped] = new Entry(payload.ToArray(), payload.Length, timestamp);
        if (unwrapped > _highestSequence)
            _highestSequence = unwrapped;

        Trim();
        V12Trace.Plot("Voice Jitter Depth", _packets.Count);
        return true;
    }

    /// <summary>
    /// Takes the next frame in order. Returns false when there is nothing to play
    /// yet (the caller should output silence); returns true with
    /// <see cref="VoiceFrame.IsLost"/> when a packet is declared lost.
    /// </summary>
    public bool TryRead(out VoiceFrame frame)
    {
        using var _zone = V12Trace.BeginZone("Voice.Jitter.TryRead", V12Trace.Colors.Audio);

        frame = default;

        if (!_started)
            return false;

        if (_packets.TryGetValue(_nextSequence, out Entry entry))
        {
            _packets.Remove(_nextSequence);
            _nextSequence++;
            _gapSinceMs = -1;
            frame = new VoiceFrame(entry.Payload, entry.Length, entry.Timestamp, isLost: false);
            return true;
        }

        // Nothing at all pending: starved, not lossy. Output silence and wait.
        if (_nextSequence > _highestSequence)
        {
            _gapSinceMs = -1;
            return false;
        }

        // A later packet exists, so this one is missing. Hold briefly for a
        // reordered packet, then declare it lost.
        long now = _clock();
        if (_gapSinceMs < 0)
        {
            _gapSinceMs = now;
            return false;
        }

        if (now - _gapSinceMs < _gapTimeoutMs)
            return false;

        _nextSequence++;
        _gapSinceMs = -1;
        frame = new VoiceFrame(null, 0, 0, isLost: true);
        return true;
    }

    public void Clear()
    {
        _packets.Clear();
        _started = false;
        _nextSequence = 0;
        _highestSequence = 0;
        _gapSinceMs = -1;
    }

    private void Trim()
    {
        while (_packets.Count > _capacity)
        {
            long lowest = long.MaxValue;
            foreach (long key in _packets.Keys)
            {
                if (key < lowest)
                    lowest = key;
            }

            if (lowest == long.MaxValue)
                return;

            _packets.Remove(lowest);
            if (lowest >= _nextSequence)
                _nextSequence = lowest + 1;
        }
    }

    private long Unwrap(ushort sequence)
    {
        long candidate = (_nextSequence & ~0xFFFFL) | sequence;

        if (candidate - _nextSequence > 32_767)
            candidate -= 65_536;
        else if (_nextSequence - candidate > 32_768)
            candidate += 65_536;

        return candidate;
    }
}

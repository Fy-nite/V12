using Concentus;
using Concentus.Enums;
using V12.Voice.Tracing;

namespace V12.Voice;

/// <summary>
/// Opus encoder through Concentus. Concentus is managed, so a gamepak does not
/// ship another native asset per platform; the cost is a little more CPU than
/// libopus, which is irrelevant for a handful of voice streams.
/// </summary>
internal sealed class OpusVoiceEncoder : IVoiceEncoder
{
    private readonly IOpusEncoder _encoder;
    private readonly VoiceSettings _settings;

    internal OpusVoiceEncoder(VoiceSettings settings)
    {
        _settings = settings.Clone();

        _encoder = OpusCodecFactory.CreateEncoder(
            _settings.SampleRate,
            _settings.Channels,
            OpusApplication.OPUS_APPLICATION_VOIP,
            messageLogger: null!);

        _encoder.Bitrate = _settings.Bitrate;
        _encoder.Complexity = Math.Clamp(_settings.Complexity, 0, 10);
        _encoder.UseInbandFEC = _settings.ForwardErrorCorrection;
        _encoder.UseVBR = true;
        _encoder.PacketLossPercent = Math.Clamp(_settings.ExpectedPacketLossPercent, 0, 100);
        _encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
    }

    public int SamplesPerFrame => _settings.SamplesPerFrame;
    public int Channels => _settings.Channels;

    public int Encode(ReadOnlySpan<float> pcm, Span<byte> destination)
    {
        int required = SamplesPerFrame * Channels;
        if (pcm.Length < required)
            throw new ArgumentException($"A frame needs {required} samples.", nameof(pcm));
        if (destination.Length > VoicePacket.MaxPayloadSize)
            destination = destination[..VoicePacket.MaxPayloadSize];

        using var _zone = V12Trace.BeginZone("Voice.Codec.Encode", V12Trace.Colors.Audio);

        return _encoder.Encode(pcm[..required], SamplesPerFrame, destination, destination.Length);
    }

    public void Reset() => _encoder.ResetState();

    public void Dispose()
    {
        if (_encoder is IDisposable disposable)
            disposable.Dispose();
    }
}

/// <summary>Opus decoder, including packet-loss concealment for missing frames.</summary>
internal sealed class OpusVoiceDecoder : IVoiceDecoder
{
    private readonly IOpusDecoder _decoder;
    private readonly VoiceSettings _settings;

    internal OpusVoiceDecoder(VoiceSettings settings)
    {
        _settings = settings.Clone();

        _decoder = OpusCodecFactory.CreateDecoder(
            _settings.SampleRate,
            _settings.Channels,
            messageLogger: null!);
    }

    public int SamplesPerFrame => _settings.SamplesPerFrame;
    public int Channels => _settings.Channels;

    public int Decode(ReadOnlySpan<byte> packet, Span<float> pcm)
    {
        int required = SamplesPerFrame * Channels;
        if (pcm.Length < required)
            throw new ArgumentException($"A frame needs {required} samples.", nameof(pcm));

        using var _zone = V12Trace.BeginZone("Voice.Codec.Decode", V12Trace.Colors.Audio);

        return _decoder.Decode(packet, pcm[..required], SamplesPerFrame, decode_fec: false);
    }

    public int DecodeLost(Span<float> pcm)
    {
        int required = SamplesPerFrame * Channels;
        if (pcm.Length < required)
            throw new ArgumentException($"A frame needs {required} samples.", nameof(pcm));

        using var _zone = V12Trace.BeginZone("Voice.Codec.DecodeLost", V12Trace.Colors.Audio);

        // An empty packet plus decode_fec asks Opus to extrapolate the lost frame.
        return _decoder.Decode(ReadOnlySpan<byte>.Empty, pcm[..required], SamplesPerFrame, decode_fec: true);
    }

    public void Reset() => _decoder.ResetState();

    public void Dispose()
    {
        if (_decoder is IDisposable disposable)
            disposable.Dispose();
    }
}

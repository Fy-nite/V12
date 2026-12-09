using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using V12.Audio;
using V12.Core;
using V12.Core.Audio;
using V12.Core.NetworkCable;
using V12.Core.Networking;
using V12.Voice;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the voice pipeline end to end: framing, reordering, concealment, the
/// encode/decode round trip, and the raw voice channel on the LiteNetLib transport.
/// </summary>
public sealed class VoiceTests
{
    private static VoiceSettings Settings() => new()
    {
        SampleRate = 48_000,
        Channels = 1,
        FrameMilliseconds = 20,
        Bitrate = 24_000,
        GateThresholdDb = -90f,
    };

    private static float[] SpeechFrame(VoiceSettings settings, float amplitude = 0.5f, float frequency = 220f)
    {
        var pcm = new float[settings.SamplesPerFrame];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = amplitude * MathF.Sin(2 * MathF.PI * frequency * i / settings.SampleRate);
        return pcm;
    }

    // ── Framing ────────────────────────────────────────────────────────────────

    [Fact]
    public void Packet_RoundTripsHeaderAndPayload()
    {
        var header = new VoicePacketHeader(sequence: 1234, speakerId: 42, timestamp: 96_000);
        var payload = new byte[] { 1, 2, 3, 4, 5 };
        var wire = new byte[VoicePacket.HeaderSize + payload.Length];

        int length = VoicePacket.Write(wire, header, payload);
        Assert.Equal(wire.Length, length);

        Assert.True(VoicePacket.TryRead(wire, out var read, out var readPayload));
        Assert.Equal(header.Sequence, read.Sequence);
        Assert.Equal(header.SpeakerId, read.SpeakerId);
        Assert.Equal(header.Timestamp, read.Timestamp);
        Assert.Equal(VoicePacketHeader.CurrentVersion, read.Version);
        Assert.Equal(payload, readPayload.ToArray());
    }

    [Fact]
    public void Packet_RejectsShortAndWrongVersionFrames()
    {
        Assert.False(VoicePacket.TryRead(new byte[VoicePacket.HeaderSize - 1], out _, out _));

        var wire = new byte[VoicePacket.HeaderSize];
        VoicePacket.Write(wire, new VoicePacketHeader(1, 1, 0), ReadOnlySpan<byte>.Empty);
        wire[0] = 99;
        Assert.False(VoicePacket.TryRead(wire, out _, out _));
    }

    [Fact]
    public void Packet_CanRewriteSpeakerId()
    {
        var wire = new byte[VoicePacket.HeaderSize];
        VoicePacket.Write(wire, new VoicePacketHeader(1, speakerId: 7, timestamp: 0), ReadOnlySpan<byte>.Empty);
        wire[0] = VoicePacketHeader.CurrentVersion;

        Assert.True(VoicePacket.TryRewriteSpeakerId(wire, 2001));
        Assert.True(VoicePacket.TryRead(wire, out var header, out _));
        Assert.Equal(2001u, header.SpeakerId);
    }

    // ── Jitter buffer ──────────────────────────────────────────────────────────

    [Fact]
    public void JitterBuffer_ReordersPackets()
    {
        long now = 0;
        var buffer = new VoiceJitterBuffer(capacity: 8, gapTimeoutMs: 40, clock: () => now);

        Assert.True(buffer.Push(1, new byte[] { 1 }, 0));
        Assert.True(buffer.Push(3, new byte[] { 3 }, 0));
        Assert.True(buffer.Push(2, new byte[] { 2 }, 0));

        Assert.True(buffer.TryRead(out var first));
        Assert.Equal(1, first.Payload![0]);
        Assert.True(buffer.TryRead(out var second));
        Assert.Equal(2, second.Payload![0]);
        Assert.True(buffer.TryRead(out var third));
        Assert.Equal(3, third.Payload![0]);
    }

    [Fact]
    public void JitterBuffer_DropsDuplicatesAndLatePackets()
    {
        long now = 0;
        var buffer = new VoiceJitterBuffer(capacity: 8, gapTimeoutMs: 40, clock: () => now);

        Assert.True(buffer.Push(10, new byte[] { 10 }, 0));
        Assert.False(buffer.Push(10, new byte[] { 10 }, 0));

        Assert.True(buffer.TryRead(out _));

        // Sequence 9 is behind the play head now.
        Assert.False(buffer.Push(9, new byte[] { 9 }, 0));
    }

    [Fact]
    public void JitterBuffer_HoldsForReorderingThenConceals()
    {
        long now = 100;
        var buffer = new VoiceJitterBuffer(capacity: 8, gapTimeoutMs: 40, clock: () => now);

        buffer.Push(1, new byte[] { 1 }, 0);
        buffer.Push(3, new byte[] { 3 }, 0);

        Assert.True(buffer.TryRead(out var first));
        Assert.Equal(1, first.Payload![0]);

        // Packet 2 is missing but still inside the reordering window.
        Assert.False(buffer.TryRead(out _));

        now += 41;
        Assert.True(buffer.TryRead(out var lost));
        Assert.True(lost.IsLost);

        Assert.True(buffer.TryRead(out var third));
        Assert.Equal(3, third.Payload![0]);
    }

    [Fact]
    public void JitterBuffer_AcceptsAReorderedPacketInsideTheWindow()
    {
        long now = 100;
        var buffer = new VoiceJitterBuffer(capacity: 8, gapTimeoutMs: 40, clock: () => now);

        buffer.Push(1, new byte[] { 1 }, 0);
        buffer.Push(3, new byte[] { 3 }, 0);

        Assert.True(buffer.TryRead(out _));
        Assert.False(buffer.TryRead(out _));

        now += 10;
        Assert.True(buffer.Push(2, new byte[] { 2 }, 0));
        Assert.True(buffer.TryRead(out var second));
        Assert.Equal(2, second.Payload![0]);
        Assert.False(second.IsLost);
    }

    [Fact]
    public void JitterBuffer_ResynchronisesAfterLongSilence()
    {
        long now = 0;
        var buffer = new VoiceJitterBuffer(capacity: 8, gapTimeoutMs: 40, clock: () => now);

        for (ushort seq = 1; seq <= 3; seq++)
            buffer.Push(seq, new byte[] { (byte)seq }, 0);
        while (buffer.TryRead(out _)) { }

        // A sender that paused for a minute comes back far ahead of the play head.
        Assert.True(buffer.Push(1000, new byte[] { 99 }, 0));
        Assert.True(buffer.TryRead(out var resumed));
        Assert.Equal(99, resumed.Payload![0]);
        Assert.False(resumed.IsLost);
    }

    [Fact]
    public void JitterBuffer_HandlesSequenceWrap()
    {
        long now = 0;
        var buffer = new VoiceJitterBuffer(capacity: 8, gapTimeoutMs: 40, clock: () => now);

        buffer.Push(65535, new byte[] { 1 }, 0);
        buffer.Push(0, new byte[] { 2 }, 0);
        buffer.Push(1, new byte[] { 3 }, 0);

        Assert.True(buffer.TryRead(out var a));
        Assert.True(buffer.TryRead(out var b));
        Assert.True(buffer.TryRead(out var c));
        Assert.Equal(new byte[] { 1, 2, 3 }, new[] { a.Payload![0], b.Payload![0], c.Payload![0] });
    }

    // ── Codec ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Codec_RoundTripsAVoiceFrame()
    {
        var settings = Settings();
        var packet = new byte[VoicePacket.HeaderSize + VoicePacket.MaxPayloadSize];

        using var sender = new VoiceSender(settings);
        int length = sender.Encode(SpeechFrame(settings), speakerId: 5, packet);
        Assert.True(length > VoicePacket.HeaderSize);

        Assert.True(VoicePacket.TryRead(packet.AsSpan(0, length), out var header, out var payload));
        Assert.Equal(5u, header.SpeakerId);

        using var receiver = new VoiceReceiver(settings, header.SpeakerId);
        Assert.True(receiver.Push(header, payload));

        var pcm = new float[settings.SamplesPerFrame];
        Assert.Equal(settings.SamplesPerFrame, receiver.Read(pcm));
        Assert.True(pcm.Max(Math.Abs) > 0.05f, "decoded audio should not be silence");
    }

    [Fact]
    public void Sender_GatesSilenceAndSendsSpeech()
    {
        var settings = new VoiceSettings { GateThresholdDb = -40f, GateHoldFrames = 0 };
        var packet = new byte[VoicePacket.HeaderSize + VoicePacket.MaxPayloadSize];

        using var sender = new VoiceSender(settings);

        Assert.Equal(0, sender.Encode(new float[settings.SamplesPerFrame], 1, packet));
        Assert.Equal(1, sender.FramesGated);

        Assert.True(sender.Encode(SpeechFrame(settings), 1, packet) > 0);
        Assert.Equal(1, sender.FramesSent);
    }

    [Fact]
    public void Receiver_StarvesSilentlyThenConcealsALoss()
    {
        var settings = Settings();
        long now = 0;

        using var receiver = new VoiceReceiver(settings, 9, () => now);
        var pcm = new float[settings.SamplesPerFrame];

        Assert.Equal(0, receiver.Read(pcm));
        Assert.True(receiver.StarvedFrames > 0);

        var packet = new byte[VoicePacket.HeaderSize + VoicePacket.MaxPayloadSize];
        using var sender = new VoiceSender(settings);

        sender.Encode(SpeechFrame(settings), 9, packet);
        VoicePacket.TryRead(packet, out var first, out var firstPayload);
        Assert.True(receiver.Push(first, firstPayload));
        Assert.True(receiver.Read(pcm) > 0);

        // Skip sequence 2 entirely, deliver 3, then let the gap time out.
        sender.Encode(SpeechFrame(settings), 9, packet);
        sender.Encode(SpeechFrame(settings), 9, packet);
        VoicePacket.TryRead(packet, out var third, out var thirdPayload);
        receiver.Push(third, thirdPayload);

        Assert.Equal(0, receiver.Read(pcm));
        now += 100;
        Assert.True(receiver.Read(pcm) > 0);
        Assert.Equal(1, receiver.FramesConcealed);
    }

    // ── Sample ring and gate ──────────────────────────────────────────────────

    [Fact]
    public void SampleRing_WrapsAndPreservesOrder()
    {
        var ring = new VoiceSampleRing(4);

        Assert.Equal(4, ring.Write(new float[] { 1, 2, 3, 4 }));
        var first = new float[3];
        Assert.Equal(3, ring.Read(first));
        Assert.Equal(new[] { 1f, 2f, 3f }, first);

        Assert.Equal(3, ring.Write(new float[] { 5, 6, 7 }));
        var second = new float[4];
        Assert.Equal(4, ring.Read(second));
        Assert.Equal(new[] { 4f, 5f, 6f, 7f }, second);
    }

    [Fact]
    public void Gate_ComputesLevelAndHoldsOpen()
    {
        var gate = new VoiceGate(thresholdDb: -40f, holdFrames: 2);

        Assert.False(gate.Process(new float[480], out var silentLevel));
        Assert.True(float.IsNegativeInfinity(silentLevel));

        Assert.True(gate.Process(SpeechFrame(Settings()), out var level));
        Assert.True(level > -40f, $"level {level} should be above the threshold");

        // Two held frames, then it closes.
        Assert.True(gate.Process(new float[480], out _));
        Assert.True(gate.Process(new float[480], out _));
        Assert.False(gate.Process(new float[480], out _));
    }

    // ── Capture contract ──────────────────────────────────────────────────────

    [Fact]
    public async System.Threading.Tasks.Task NullEngine_ProvidesSilentCapture()
    {
        await using var engine = new NullAudioEngine();
        await engine.StartAsync();

        Assert.IsAssignableFrom<IAudioCaptureProvider>(engine);

        using var capture = ((IAudioCaptureProvider)engine).OpenCapture(default);
        capture.Start();

        var buffer = new float[480];

        // The null stream is paced to wall-clock time, so give it one buffer of real time.
        Assert.True(
            SpinWait.SpinUntil(() => capture.Read(buffer) > 0, TimeSpan.FromSeconds(2)),
            "the silent capture stream should produce paced samples");

        Assert.All(buffer, sample => Assert.Equal(0f, sample));
    }

    // ── Transport ─────────────────────────────────────────────────────────────

    [Fact]
    public void VoiceChannel_RelaysAClientFrameToTheOtherClient()
    {
        int port = FreeUdpPort();

        using var host = new NetworkHost(port, new NetworkCables());
        using var clientA = new NetworkClient("127.0.0.1", port, new NetworkCables());
        using var clientB = new NetworkClient("127.0.0.1", port, new NetworkCables());

        var receivedByB = new List<byte[]>();
        clientB.VoiceReceived += frame =>
        {
            lock (receivedByB) receivedByB.Add(frame.ToArray());
        };

        _ = host.StartAsync();
        _ = clientA.ConnectAsync();
        _ = clientB.ConnectAsync();

        Assert.True(
            SpinWait.SpinUntil(() => host.ClientCount == 2, TimeSpan.FromSeconds(10)),
            "both clients should connect");
        Assert.True(
            SpinWait.SpinUntil(() => clientA.IsConnected && clientB.IsConnected, TimeSpan.FromSeconds(10)),
            "both clients should report connected");

        var packet = new byte[VoicePacket.HeaderSize + 4];
        VoicePacket.Write(
            packet,
            new VoicePacketHeader(sequence: 1, speakerId: 42, timestamp: 0),
            new byte[] { 9, 8, 7, 6 });

        Assert.True(clientA.SendVoice(packet));

        Assert.True(
            SpinWait.SpinUntil(() =>
            {
                lock (receivedByB) return receivedByB.Count > 0;
            }, TimeSpan.FromSeconds(5)),
            "client B should receive the relayed frame");

        lock (receivedByB)
        {
            Assert.Single(receivedByB);
            Assert.True(VoicePacket.TryRead(receivedByB[0], out var header, out var payload));
            Assert.Equal(4, payload.Length);
            Assert.Equal(new byte[] { 9, 8, 7, 6 }, payload.ToArray());

            // The host replaces the claimed id with the connection's id.
            Assert.NotEqual(42u, header.SpeakerId);
            Assert.True(header.SpeakerId >= 1000u);
        }
    }

    // ── VoiceSystem integration ───────────────────────────────────────────────

    [Fact]
    public void VoiceSystem_OpensAChannelForAnIncomingSpeaker()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        hostRoot.Registry.Register("IAudioEngine", new NullAudioEngine());
        hostRoot.Initialize();

        var hostWorld = hostRoot.CreateWorld("VoiceHostWorld");
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;
        using var hostLink = NetworkWorldLink.Host(hostSession, port);

        var clientRoot = new GameRoot();
        var clientWorld = new World("VoiceClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.Paused);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var system = hostRoot.Registry.Get<VoiceSystem>("VoiceSystem");
        Assert.NotNull(system);

        var packet = new byte[VoicePacket.HeaderSize + 4];
        VoicePacket.Write(
            packet,
            new VoicePacketHeader(sequence: 1, speakerId: 1010, timestamp: 0),
            new byte[] { 1, 2, 3, 4 });

        Assert.True(
            SpinWait.SpinUntil(() => clientLink.SendVoice(packet), TimeSpan.FromSeconds(10)),
            "the client should connect and send a voice frame");

        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    system!.Update(hostRoot);
                    return system.SpeakerCount > 0;
                },
                TimeSpan.FromSeconds(5)),
            "the host should decode the incoming speaker and open a channel");
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }
}

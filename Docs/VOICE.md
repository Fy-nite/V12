# V12 Voice

Networked voice chat for a V12 world session. UDP through LiteNetLib, Opus
through Concentus, one `Stream` audio channel per remote speaker.

The model is Unity's, split into three pieces:

| Piece | Role |
| --- | --- |
| `AudioListenerComponent` | The ear. Already existed; voice reuses it. |
| `VoiceSpeakerComponent` | A remote player's mouth. One voice channel, positioned in the scene. |
| `VoiceMicrophoneComponent` | The local player's microphone. One per process. |

## Where it lives

| Project | Responsibility |
| --- | --- |
| `V12.Voice` | Opus encode/decode, packet framing, jitter buffer, gate, sample ring. No networking, no engine. |
| `V12.Audio` | `IAudioCapture` / `IAudioCaptureProvider` capture contract, plus `NullAudioCapture`. |
| `V12.Audio.OwnAudio` | Capture over `AudioEngine.OpenBufferedInputStream`. |
| `V12-Engine/Core/NetworkCable` | Raw voice frames on LiteNetLib channel 2, host relay. |
| `V12-Engine/Core/Audio/VoiceSystem` | Threads, channel creation, spatial routing. |

The split is deliberate. `V12.Audio` never references the network, `V12.Voice`
never references the engine, and the renderer never sees any of it.

## Demo

`V12-Samples/HelloMultiplayer` is the runnable version of this document: a
hostable Multiplayer Demo variant with a microphone on the local player, a
speaker on every avatar, and a marker above each head that pulses while that
player is talking.

```powershell
.\scripts\run-host.ps1 -Demo HelloMultiplayer -Xr off
.\scripts\run-client.ps1 -Demo HelloMultiplayer -Xr off
```

`M` mutes, `T` toggles push-to-talk, hold `V` to talk. The sample is also a
manual test case: if the marker lights up on the other peer, the whole path
(capture, encode, transport, relay, jitter buffer, decode, channel) is alive.
The scene wiring is covered by `HelloMultiplayerWorldTests`.

## Scene setup

One listener, one microphone, and a speaker per remote player. A speaker
carries the server-assigned player id; the id replicates, so every peer agrees
whose voice belongs to which element.

```xml
<!-- The ear. Falls back to the active camera when absent. -->
<Element name="Listener">
  <Component type="AudioListenerComponent" />
</Element>

<!-- The local player's microphone. Local only; it does not replicate. -->
<Element name="LocalPlayer">
  <Component type="VoiceMicrophoneComponent"
             Enabled="True" Muted="False"
             PushToTalk="False" Held="True"
             Gain="1" GateThresholdDb="-50" />
</Element>

<!-- One per remote player. Spawn it wherever the avatar is. -->
<Element name="Player_1010">
  <LocalTransform>
    <Position>0,1.6,0</Position>
  </LocalTransform>
  <Component type="VoiceSpeakerComponent"
             PlayerId="1010"
             Volume="1" MinDistance="1.5" MaxDistance="30"
             SpatialBlend="1" Attenuation="InverseDistance" />
</Element>
```

`PlayerId` is the id the host hands out (`NetworkHost.OnClientConnected`, and
the `PlayerWelcome` message the sample games already read). Bind it when the
player spawns. A speaker with `PlayerId = 0` stays silent.

A speaker without a matching element still plays, centred at full volume. That
is intentional: a missing avatar should not mute chat.

## Host setup

Two things have to be true before voice works:

1. The audio backend has input enabled **before** `StartAsync`, because the
   device is opened with the engine:
   ```csharp
   var audio = new OwnAudioEngine(new AudioEngineOptions
   {
       SampleRate = 48_000,
       Channels = 2,
       BufferSize = 256,
       EnableInput = true,          // required for capture
       InputDeviceName = null,      // default input device
   });

   root.Registry.Register("IAudioEngine", audio);
   root.Initialize();
   ```
2. The world session has a `NetworkWorldLink` (host or client). Voice attaches
   to the session's link and detaches when it goes away.

NovaV2 enables input by default, so a normal launch is enough. `--no-mic` skips
input entirely and `--input-device <name>` picks a device (a substring match).
A host that builds its own `IAudioEngine` must set
`AudioEngineOptions.EnableInput = true` before `StartAsync`.

Nothing else is wired by hand: `GameRoot` registers `VoiceSystem` as
`"VoiceSystem"` and it does the rest.

## How the audio flows

**Transmit**

```
capture device -> IAudioCapture.Read -> mono ring -> gate -> Opus -> VoicePacket
    -> NetworkWorldLink.SendVoice -> channel 2 (Sequenced)
```

**Receive**

```
channel 2 -> NetworkWorldLink.VoiceFrameReceived -> per-speaker jitter buffer
    -> Opus decode -> Stream channel -> Voice bus -> master
```

The host relays. A client sends to the host; the host forwards to the other
clients, skipping the sender. The host rewrites the speaker id in each packet
with the connection's authenticated id, so a client cannot speak as somebody
else. There is no peer-to-peer path yet; adding one later is a link-layer
change and does not touch the codec or the components.

## Threads

Voice never runs on the fixed-step tick.

| Thread | Work |
| --- | --- |
| `V12 Voice Capture` | Read the device, mix to mono, gate, encode, send one packet per frame. |
| `V12 Voice Playback` | One decoded frame per speaker per interval, written into that speaker's channel. |
| LiteNetLib poll | Parses and buffers incoming packets. |
| Game tick | Creates/destroys channels, writes gain/pan/mute from components. |

That is also why the game tick does not need to be multithreaded for voice: the
only per-tick work is a handful of property writes.

## Bandwidth and latency

At the defaults (48 kHz mono, 20 ms frames, 24 kbps):

- ~60 bytes of Opus payload per frame, ~3 kB/s per stream.
- 8 players on the host: 7 outbound streams, about 180 kbit/s.
- Each client: 1 up and 7 down, about 210 kbit/s.

One-way latency is roughly one frame (20 ms) plus the jitter buffer (up to
40 ms) plus the network and the host hop. In a lobby on the same continent,
expect 60 to 120 ms. That is normal for voice chat and far below the point at
which conversation breaks down.

## Configuration

`VoiceSystem.Settings` is a `VoiceSettings`. Set it before the first voice
session; both ends must agree on sample rate, channels and frame length.

| Property | Default | Notes |
| --- | --- | --- |
| `SampleRate` | `48000` | Must be one of 8000, 12000, 16000, 24000, 48000, and must match the audio engine |
| `Channels` | `1` | Mono; the mixer pans it |
| `FrameMilliseconds` | `20` | Opus frame length |
| `Bitrate` | `24000` | 24 kbps is plenty for speech |
| `Complexity` | `5` | 0 to 10 |
| `ForwardErrorCorrection` | `true` | Redundant copy of the previous frame |
| `ExpectedPacketLossPercent` | `10` | Tunes FEC and bitrate |
| `GateThresholdDb` | `-50` | Silence below this is not transmitted |
| `GateHoldFrames` | `3` | Keeps word tails from being clipped |
| `JitterGapMilliseconds` | `40` | Reordering window before a packet is lost |
| `JitterCapacity` | `16` | Caps buffered latency |

If the engine runs at a rate Opus cannot produce (44.1 kHz, for example), voice
logs a warning and stays disabled rather than playing back sharp.

`VoiceSystem` also exposes `Enabled`, `MicrophoneMuted`, `LastInputLevelDb`,
`SpeakerCount` and `IsCapturing` for a settings menu or a talking indicator.
Each `VoiceSpeakerComponent` carries `IsSpeaking`, written by the system on the
game thread and never replicated, so a scene can show who is talking without
polling the network. Push-to-talk is the same story: set
`VoiceMicrophoneComponent.PushToTalk`, then drive `Held` from an input action.
The capture device stays open either way; only packets are gated, so the first
syllable is not lost to a device open.

## Limitations

These are known and deliberate for the first version:

- **No echo cancellation.** A headset is the supported configuration. Open
  speakers will feed back. Most headsets also handle their own noise
  suppression, which covers the common case.
- **No encryption.** Voice is a trusted-session feature, like the rest of the
  netcode today. A shared session key and a per-packet MAC is the planned next
  step for public servers.
- **Star relay only.** One extra hop through the host. P2P is a link-layer
  option to add later.
- **Stereo pan, not HRTF.** Voice is positioned with the same distance
  attenuation and equal-power pan as every other source. No binaural rendering.
- **No comfort noise.** A gated sender is simply silent.
- **Mono encode.** Spatialisation happens on playback, not by sending two
  channels.

## Validation

- `V12.Architecture.Tests/VoiceTests.cs` covers framing, ordering, concealment,
  the encode/decode round trip, the gate, the sample ring, the silent capture
  stream, the raw transport channel (including host relay and id rewriting), and
  `VoiceSystem` opening a channel for an incoming speaker.
- `V12.Architecture.Tests/HelloMultiplayerWorldTests.cs` covers the sample scene
  wiring (microphone, listener, voice mixer), the talking indicator, and
  `GameRoot.LaunchArguments`.
- The full architecture suite passes with the LiteNetLib channel fix.

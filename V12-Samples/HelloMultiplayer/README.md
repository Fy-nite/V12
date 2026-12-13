# Hello Multiplayer

The smallest V12 sample that is actually two things at once: a networked session
you can host, and voice chat you can hear. It exists to show the voice stack and
to be a manual test for it.

It is built on the Multiplayer Demo: host-authoritative avatars, client
prediction, one controller for desktop and XR. The difference is that every
avatar now has a mouth and every player has a microphone.

## What you should see

- Start a host, then one or more clients.
- Every player gets a body. The host's body and each client's body are visible to
  the others.
- Walk around with WASD. Voice is positional: a player behind you is panned
  behind you, and past `MaxDistance` they drop out.
- Talk, and a green cube above your avatar pulses for everyone. That marker is
  driven by incoming voice packets, not by a guess.
- Everyone carries their own voice id, so two people talking at once are two
  channels, not a mixed blob.

## Controls

**Desktop**

- `WASD` moves, mouse looks, left-click or right-click captures the pointer,
  `Escape` releases it. Mouse look is only published while captured.
- `M` mutes the microphone.
- `T` toggles between push-to-talk and an open microphone with a voice-activity
  gate.
- Hold `V` to talk. Push-to-talk is on by default, so hold `V`; with `T` toggled
  off the gate decides and `V` is a no-op.

**XR**

Start XR explicitly with `--xr on` (or `-Xr on` to the scripts). The sample ships
flat by default so a desktop launch is not stolen by a headset runtime. In XR the
headset owns the view, the left stick moves the rig, the right stick turns it.
Voice works the same. The marker sits above the avatar's head.

## Why the camera is not a child of the avatar

The desktop camera is a child of the local `Player` element, not of the
replicated avatar. That is deliberate:

- The host owns the avatar transform and replicates it.
- A client predicts its own movement, so its `Player` root carries the camera and
  runs ahead of the replicated avatar.
- The controller copies the avatar position into the `Player` root on the host
  (`FollowAvatar`) and into the predicted position on a client
  (`PredictAndSendInput`).

Parenting the camera to the avatar would fight the replicated transform on a
client. If a client's view does not follow, the welcome probably did not resolve
its avatar. The log says `[HelloMultiplayer] Assigned avatar ...` when it does,
and the sample falls back to the `Avatar_<playerId>` name if the uid is missing.

The client keeps its own replicated body visible, so looking down shows the
avatar you are standing in. Each spawned avatar carries
`LocalViewOverrideComponent` with `Targets = "Head"` and
`XrTargets = "LeftHand;RightHand"`, so the owning client hides its own head (the
head cube sits exactly at the desktop camera eye height) and the replicated
hands while XR is active (the tracked hands come from the local rig). The host
and every other client still see the full avatar. If you see a large blue block
filling the view, the sample is stale and needs a rebuild.

## Hearing yourself

You do not hear yourself by default, which is normal for voice chat. Two ways to
check your microphone:

- Watch the marker above your own avatar. The host now pulses it while the local
  gate is transmitting, driven by the capture side rather than incoming packets.
- Pass `--voice-monitor` to play your microphone back into the `Voice` bus. Use
  headphones; this is an opt-in sidetone, not echo cancellation.

`V` only matters when push-to-talk is on. The sample ships with it on, so hold
`V` to talk; `T` switches to the open microphone and then the gate decides. The
log prints `[Voice] Transmit on/off` when the transmit state changes.

## If you cannot move

The sample is desktop-first: `manifest.json` sets `"Xr": false`. If WASD does
nothing:

1. Click the game window. Keyboard and mouse look only reach the game while it
   is focused, and mouse look is only published while the pointer is captured
   (left-click or right-click to capture, `Escape` to release). The Godot
   editor's embedded game tab can keep focus for the editor itself; for input
   testing run the renderer build, not `-UseGame`.
2. Look for `[HelloMultiplayer] XR is active` in the log. If OpenXR started, the
   controller deliberately uses the headset and ignores WASD. Pass `--xr off`
   (or `-Xr off` to the scripts) to force flat.
3. Look for `[HelloMultiplayer] Started. World='...'`. If the world is not
   `HelloMultiplayer`, the `--game` path did not resolve and the host fell back
   to its own demo scene, which has no player controller.
4. Set `V12_MP_DEBUG=1` for a once-per-second line with the movement axes,
   position, XR state and whether an avatar is assigned.
5. On a client, look for `[HelloMultiplayer] Local rig 'Player' is now simulated
   by player N`. Without it the welcome never resolved, the rig is a spectator
   and its components do not tick.
6. For performance, use the renderer build (`~/.purr/renderers/...`), not
   `-UseGame`. The editor path embeds the game in the Godot editor and is much
   slower. `-Arguments '--fps-log'` prints the engine frame cost.

## Player: the engine rig

Movement, look, mouse capture and XR come from the engine, not a sample
controller:

- `PlayerRigComponent` samples desktop or XR input and steps the floor rig. It is
  the composition root the samples use (`input source -> intent -> motion mode ->
  body step`).
- `PlayerViewRigComponent` follows the rig with the desktop camera and the XR
  origin, and owns the pitch/capture.
- `HelloVoiceInputComponent` adds only `M`, `T`, `V` and a left-click capture.
- `HelloAvatarSyncComponent` copies the rig pose onto the avatar this peer owns.

Heavy multiplayer samples author the player tree instead. This sample uses
`PlayerRigComponent` because the player is a simple floor rig with no collision
body; it needs no sample-specific movement controller.

## Run it

From the repo root, the scripts are the shortest path and already know how to
build/launch a sample:

```powershell
.\scripts\run-host.ps1 -Demo HelloMultiplayer -Xr off
.\scripts\run-client.ps1 -Demo HelloMultiplayer -Xr off
```

Run the second command in another terminal. The scripts set `V12_MP_MODE`,
`V12_MP_PORT` and `V12_MP_HOST`, which this sample still honours. They also pass
`-Arguments` through to the app, so the gamepak switches work from the scripts:

```powershell
.\scripts\run-host.ps1 -Demo HelloMultiplayer -Xr off -Arguments '--host','--port','7788'
.\scripts\run-client.ps1 -Demo HelloMultiplayer -Xr off -Arguments '--join','127.0.0.1:7788'
```

The scripts find the renderer build under `~/.purr/renderers/<name>/<rid>/` and
prefer the console executable. That is the build to measure performance with.
`-UseGame` runs the game inside the Godot editor, which is far slower and is only
useful for iterating on code. Add `-Arguments '--fps-log'` to print CPU, wall
time and allocation every two seconds.

Without the scripts, from `NovaV2\NovaV2.Host`:

```powershell
# host
Godot_v4.8-beta3_mono_win64_console.exe --path . --xr-mode off -- `
    --game ..\..\V12-Samples\HelloMultiplayer --xr 0 --host

# client
Godot_v4.8-beta3_mono_win64_console.exe --path . --xr-mode off -- `
    --game ..\..\V12-Samples\HelloMultiplayer --xr 0 --join 127.0.0.1
```

The sample reads `GameRoot.LaunchArguments`, so both spellings work. The join
target takes an optional inline port, so one switch is enough:

```powershell
# host on every interface, default port
.\bin\HelloMultiplayer.exe --host

# host on one address only (clients must reach that address)
.\bin\HelloMultiplayer.exe --host 192.168.0.107
.\bin\HelloMultiplayer.exe --host 192.168.0.107:7788

# client: no environment variable needed
.\bin\HelloMultiplayer.exe --join 192.168.0.107
.\bin\HelloMultiplayer.exe --join 192.168.0.107:7788
```

| Argument | Meaning |
|---|---|
| `--host` | Host on all interfaces (`0.0.0.0`), default port |
| `--host 192.168.0.107` | Host listening only on that address |
| `--host 192.168.0.107:7788` | Host on that address and port |
| `--bind 192.168.0.107` | Same bind, spelled out; also hosts on its own |
| `--join 10.0.0.5` | Join a host on `7777` (alias: `--server`) |
| `--join 10.0.0.5:7788` | Join a host on a specific port |
| `--join [::1]:7788` | IPv6 endpoint |
| `--mode client --host 10.0.0.5` | Old join shorthand; only reads as a join with `--mode client` |
| `--HostAddress 10.0.0.5` | Same as `--join`; the run scripts' spelling |
| `--mode host\|client\|solo` | Explicit mode |
| `--port 7777` | UDP port, default `7777` |
| `--solo` / `--off` | Local only |

A port written into the address wins over `--port`. The environment variables
still work as fallbacks: `V12_MP_HOST` (client target) and `V12_MP_BIND`
(host listen address) may each carry a port too. The parser is
`V12-Engine/Core/Networking/MultiplayerLaunchOptions.cs`; gamepaks read the raw
tokens from `GameRoot.Instance.LaunchArguments`. See
`V12-Engine/Core/CommandLine/LaunchArguments.cs`.

## Audio requirements

- Build with the audio backend, as every NovaV2 run does. `OwnAudioSharp`
  installs its native library with the package.
- An input device must exist. The host enables input by default; pass `--no-mic`
  to skip it, or `--input-device <name>` to pick one.
- **Use headphones.** There is no echo cancellation. The gate keeps an idle
  microphone off the wire, but open speakers will feed back. That is a known
  limitation, not a bug in the demo.
- If nobody is audible, check the log for `[Voice]` lines. The usual causes are
  no input device, the audio engine running at 44.1 kHz (voice needs one of Opus's
  rates), or the `Voice` bus muted in the mixer.

## What is wired in the scene

- `Player` is a `NonPersistentComponent` floor rig with `PlayerRigComponent`,
  `PlayerViewRigComponent`, `HelloVoiceInputComponent`,
  `HelloAvatarSyncComponent`, `HelloMultiplayerBootstrap` and the
  `VoiceMicrophoneComponent`. Each peer keeps its own rig, camera and mic. On a
  client, `HelloMultiplayerBootstrap` assigns that rig to the local player in the
  session authority store (`session.Authorities.Assign`), so the client is its
  simulating user even though the rig never replicates. That is what lets the
  rig's normal `Simulator` components tick on a replica world.
- `SpawnAvatar` creates one replicated avatar per player with a
  `VoiceSpeakerComponent { PlayerId }`. The id replicates, so voice packets and
  avatar elements agree on who is who.
- The host assigns each client its avatar (`AssignSimulatingUser`), so the client
  moves its own replicated body. The engine relays the transform; there is no
  custom prediction or ack protocol.
- `HelloAvatarSyncComponent` writes the local rig pose onto that avatar. When the
  avatar is assigned, it also teleports the rig to the avatar's spawn so two peers
  do not start inside each other.
- `HelloVoiceIndicatorComponent` on the marker above the head reads
  `VoiceSpeakerComponent.IsSpeaking` and scales the cube. It runs everywhere and
  writes nothing replicated.
- `AudioMixerComponent` in the scene owns the `Voice` bus, so a settings menu can
  change voice volume independently of music and SFX.

## Build and pack

```powershell
dotnet build V12-Samples/HelloMultiplayer
vcsdk pack V12-Samples/HelloMultiplayer -o bin/HelloMultiplayer.v12pak --no-renderer
```

The pak contains `paks/HelloMultiplayer.dll` and `Scenes/Main.worldml`.

`--no-renderer` leaves any `bin/HelloMultiplayer.exe` and its
`data_NovaV2.Host_windows_x86_64/` alone, and the launch scripts prefer that app
over the installed renderer. A `bin/` app exported before an engine change keeps
running the old `V12.dll` even though the pak is fresh (the sample reports
`PlayerRigComponent.Teleport is missing` and renders a frozen client view). When
the engine changed, either repack without `--no-renderer` (it copies
`~/.purr/renderers/novav2/<rid>/` beside the pak), delete the stale app, or run
with `-UseGame`, which builds the NovaV2 host from source.

## Notes

- The sample now uses the engine player stack. The old copied controller,
  prediction protocol and XR pose sync are gone, so there is no drifting
  duplicate to maintain.
- Voice is star relay: clients send to the host, the host forwards to the others.
  There is no peer-to-peer path and no encryption yet. That matches the rest of
  the netcode (trusted session).
- `docs/VOICE.md` has the full model, the thread layout and the bandwidth numbers.

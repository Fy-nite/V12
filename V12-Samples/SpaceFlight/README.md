# Space Flight

![Space Flight](screenshot.png)

A visual NovaV2 sample for the new `V12.Physics` and `V12.Gravity` packages.

The scene is a compact, scaled solar system. The ship is a normal Bepu body
falling around Earth while Earth orbits the Sun, all driven by point-mass
`GravitySourceComponent`s and the inverse-square field in `V12.Physics`.

## What you see

- A Sun at the origin with the `2k_sun.jpg` texture. Its 2,200,000-unit
  radius is compressed (the real Sun is 109 Earth radii), but its 274 m/s²
  surface gravity and `mu` are real enough that the planets orbit at sensible
  heliocentric speeds.
- Eight planets in solar order, all starting on the +X line and then orbiting
  at their own rates: Mercury, Venus, Earth, Mars, Jupiter, Saturn, Uranus and
  Neptune. Radii follow the real ordering on a "big world" scale (Earth is
  420,000 units, Jupiter 1,800,000) so each body reads as a world in the chase
  camera instead of a dot. Their orbit rings are drawn around the Sun.
- A 420,000-unit textured Earth at 9,000,000 units from the Sun, with a
  480,000-unit circular ship orbit drawn as a live cyan tube. That is a 60,000
  unit parking altitude, 1,900 m/s circular speed and a 1,390-second period.
- A textured 115,000-unit Moon orbiting Earth at 1,680,000 units. It has the
  real 1.62 m/s² surface gravity and a 450,000-unit authored sphere of
  influence. Planets are solid sphere colliders and impacts are handled
  entirely by Bepu using the ship's contact proxy and the contact material.
- A patched-conic gravity field. Inside a body's authored SOI only that body's
  gravity acts; outside every SOI the Sun owns the ship. Planet SOIs are sized
  to sit between the compressed orbits rather than from the raw mass ratio, so
  the Moon can orbit inside Earth's frame without the giants stealing the
  whole system.
- A 4096x2048 nebula panorama behind everything, rendered as the world sky.
- A dynamic rocket loaded from `Assets/rocket.glb`, with a held-space exhaust
  plume and the local circular velocity `sqrt(Mu / r)`, about 1,900 m/s. The
  visible hull is a 28 x 26 x 42 box but the contact proxy is a 28-unit sphere,
  so a landing slides instead of catching a corner and tumbling. Hull mass comes
  from the hull volume and a hull density; mass does not change a landing bounce
  against a kinematic planet, because the contact impulse scales with it.
- A cinematic camera that frames the planet the ship is currently orbiting
  (scaled for Mars/Luna), or chases the ship with a user-owned orbit angle.
  Arrow keys and the captured mouse pan/tilt the chase camera; the mouse wheel
  zooms either camera. The chase camera follows only the ship's position and
  does not rotate with the gravity field.
- A small navball fixed in the lower-right corner: a ship-relative horizon and
  meridian cross, with cyan prograde and red retrograde markers.
- Looped background music and a held-space thruster loop through the engine
  `AudioSystem` (see [Audio](#audio)).
- Console telemetry once per second: body name, altitude, speed, eccentricity,
  semi-major axis, apsides and period, computed by
  `V12.Gravity.OrbitalState`.

## Controls

| Key | Action |
|---|---|
| `[` | Slow the simulation down: 1x, 0.5x, 0.25x |
| `]` | Speed the simulation up: 2x, 4x, 8x |
| `B` | Prograde impulse burn, raises the orbit |
| `N` | Retrograde impulse burn, lowers the orbit |
| `W` / `S` | Pitch the ship up / down |
| `A` / `D` | Yaw the ship left / right |
| `Q` / `E` | Roll the ship left / right |
| `Space` | Hold for continuous nose thrust |
| `C` | Toggle the planet orbit view and the ship chase camera |
| Arrow keys | Pan and tilt the chase camera around the ship |
| Left / right mouse | Enter the chase camera if needed and capture the pointer |
| Mouse wheel | Zoom the chase camera, or the cinematic orbit view |
| `T` | Cycle attitude: prograde, retrograde, tidal lock, free |
| `R` | Reset the ship to its starting circular orbit |

A pad drives the same actions through the same `InputActionMap`, so the
keyboard and a controller work at the same time and neither has to be
selected:

| Gamepad | Action |
|---|---|
| Left stick | Yaw (X) and pitch (Y) the ship |
| Right stick | Pan and tilt the chase camera |
| LB / RB | Roll left / right |
| RT | Continuous nose thrust, proportional to the trigger |
| A / B | Prograde / retrograde impulse burn |
| X | Cycle attitude: prograde, retrograde, tidal lock, free |
| Y | Toggle the planet orbit view and the ship chase camera |
| D-pad left / right | Slow the simulation down / speed it up |
| D-pad up / down | Zoom in / out one notch |
| Back | Reset the ship to its starting circular orbit |

Stick values pass through a per-axis deadzone
(`SpaceFlightInputComponent.StickDeadzone`, 0.18) with the remaining travel
rescaled, so a resting pad cannot slowly drift the ship. Space still reports
full throttle on the button path; the trigger scales the impulse between 0 and
1 and shortens the exhaust cone to match. Shoulders are digital, so roll (like
`Q`/`E`) is a fixed rate rather than a proportional axis.

`WASD` drops the attitude hold into `Free` as soon as you touch it, so the
ship keeps the attitude you dial in. Press `T` to cycle back to prograde or
tidal lock. `Space` thrusts along the current nose direction, not along the
velocity vector, so it is also an attitude-control tool.

Time scale changes the engine fixed clock, so physics and planet motion speed
up. The fixed-step budget stays at 8 steps per rendered frame; raising it with
warp made high speeds run hundreds of physics steps per frame and collapse the
frame rate. Camera pan/tilt, mouse look, the sticks and manual `WASD`/`Q`/`E`
rotation use real frame time instead of simulation time, so they stay
responsive at any warp level. Wheel and d-pad zoom are discrete notch steps, so
warp cannot stretch them either.

`B` and `N` are real impulses on the ship body. The live orbit tube is computed
from `V12.Gravity.OrbitalState` around the body whose sphere of influence
currently contains the ship. Fly into the Moon's SOI and the tube recentres on
the Moon; the telemetry, navball horizon and cinematic camera follow the same
body. Its tube radius is constant, so a burn changes the ellipse without
visibly fattening the line. The chase camera hides the live tube: a world-space
tube that follows the ship is wider than the hull at that range, and a camera
on the orbit tangent ends up looking along the ribbon. The cinematic orbit
camera is where the projected trajectory is meant to be read. The patched-conic
field makes the local two-body conic the only field acting inside the SOI, so
the real path and the prediction agree until the ship crosses into the next
frame.

Central gravity applies no torque, so a body with no control keeps its
orientation fixed in inertial space while the camera orbits the planet. The
sample runs a kinematic prograde attitude hold by default; `T` cycles
Prograde, Retrograde, TidalLock and Free. The rocket GLB gives the hull a real
nose and tail silhouette. This is a flight-assist visual, not a torque/RCS
simulation; `WASD` and `Q`/`E` are direct attitude commands for pitch, yaw and
roll, not reaction-wheel physics.

The navball is ship-relative, not camera-relative: its centre is the nose, the
cross is the orbital-plane horizon and vertical, and the cyan/red rings are the
velocity and anti-velocity directions. Switch the attitude to `Free` and the
cross drifts as the hull holds its inertial attitude. These are screen-space HUD
curves and markers, not a physical globe, so the camera can orbit without moving
the instrument.

The chase camera captures its starting direction when you press `C`, then
freezes it in world space. The ship's changing velocity and the gravity field
no longer drag the camera around; only your arrow input, the right stick or the
mouse changes the view angle. Entering the chase camera also captures the
pointer, so mouse look works immediately. `C` back to the cinematic view
releases it, and the host's Escape fallback always gives the cursor back. Either
mouse button from the orbit view is a shortcut that enters the chase camera and
captures at the same time.

The mouse wheel zooms the chase camera in and out one notch at a time. In the
cinematic planet-orbit view it scales the framing instead, so scrolling still
does something before you switch to the chase camera. `Q`/`E` now roll the hull
left and right and drop the attitude hold into `Free`, just like `WASD`.

Mouse look consumes the host's raw relative travel rather than a normalised
action axis, so a fast sweep turns the camera the full distance instead of
being capped to one small step per frame.

`B` and `N` use small default impulses so a single tap does not throw the ship
out of the demo orbit. At the 480,000-unit reference orbit the circular speed is
1,900 m/s and escape speed is 2,686 m/s, so landing needs about 76 taps of `N`
at 25 m/s each. Raise `BoostDeltaV` / `BrakeDeltaV` in
`SpaceFlightInputComponent` for larger changes.

The telemetry line reports velocity **relative to the planet**. The collider also
carries that planet's surface velocity now, so the speed in telemetry and the
speed the contact solves against agree; before that, Earth's orbital motion was
missing from the contact frame and a "10 m/s" landing was a 12 km/s scrape.

The numbers are deliberately scaled for a watchable ~1,390-second orbit. The
floating-origin bubble below keeps the ship in local float space even though
its global position is around 9,000,000 units from the Sun.

## Floating origin

The scene is Sun-centred, so the ship's true position is millions of units from
the origin. `FloatingOriginComponent` on the ship keeps a local
float bubble: when the ship drifts more than 100,000 units from the bubble
centre, every root transform, physics body, orbit centre and the camera move
by `-shipPosition`, and `World.Origin` absorbs the shift in double precision.
The larger threshold accounts for the ship sharing Earth's heliocentric speed;
a 2,000-unit bubble rebased several times a second.

Global position is `World.Origin + local transform`. The renderer and BEPU only
ever see the local bubble; telemetry reports `global=(x,y,z)` and MCP
`get_element` returns both `local`/`worldTransform` and `globalPosition`.

The origin is runtime-only today. Saves and network sync still carry local
transforms, so a reload or a remote client must restore the same origin before
those transforms mean global positions. Real-scale planet surfaces also still
need camera-relative terrain chunks; this bubble fixes the ship and near-field
coordinates first.

`Docs/EcoVR-Planet-Design-Doc.docx` targets a 2,400 km, 1g working planet
(`PlanetProfile.EcoVRWorking`), which gives a low-orbit speed of about
4.85 km/s and a 52-minute period. The sample logs those doc numbers at startup
alongside its visual-scale numbers. The double-precision origin layer is now in
place; a full-scale planet still needs camera-relative terrain chunks on top of
it. The orbit maths already run in double through `V12.Gravity`.

## Skybox

`Assets/skybox_space.jpg` is a 4096x2048 equirectangular nebula panorama
extracted from the original `skyboxspace.glb` (kept in `SourceAssets/`, outside
the pak). It is not a mesh: `SpaceFlightScene` sets the world's
`EnvironmentComponent` to `BackgroundMode.Skybox` with

```csharp
SkyboxPath = "v12://Assets/skybox_space.jpg",
```

which NovaV2 uploads once and draws through a `PanoramaSkyMaterial`. `SkyEnergy`
scales its brightness and `SkyboxRotation` yaws it in degrees if the interesting
part of the nebula is behind the camera. If the path or file is missing, the
host falls back to the dark solid sky colour and the scene still runs.

A mesh shell is the wrong tool here even though the source model is one: the GLB
bakes a 500-unit radius into its node transforms, so any element scale
multiplies that. A shell only works while it sits between the camera and the far
clip, and a single-sided one is culled once the camera is inside it.

## Audio

The scene uses the engine `AudioSystem` and `AudioSourceComponent`. NovaV2
registers `OwnAudioEngine` and runs Godot with the Dummy audio driver, so only
one side opens the output device.

- `Assets/spaceflight.mp3` autoplays on the `Music` bus at `Volume = 0.12` and
  loops.
- `Assets/benvibrant-thruster-loop-562715.mp3` is a looped source on the plume
  element. `SpaceFlightInputComponent` starts it on the held-space rising edge
  and stops it on release, through `ThrustAudio`.

Both sources use `SpatialBlend = 0`. The chase camera sits 180 units from the
ship and the orbit camera can be thousands of units away, so a 3D source with
the component's default 40-unit maximum distance would be silent. Set
`SpatialBlend` back toward 1 and raise `MinDistance` / `MaxDistance` if you want
the thruster to pan with the camera instead.

## Build

```powershell
dotnet build V12-Samples\SpaceFlight\SpaceFlight.csproj
dotnet build NovaV2\NovaV2.Host\NovaV2.Host.csproj
```

The sample build copies `SpaceFlight.dll` and `Assets/` into
`NovaV2\NovaV2.Host\gamepaks\SpaceFlight\`, which is the folder the NovaV2 host
scans on startup. The gamepak registers an asset resolver for that folder, so
`v12://Assets/rocket.glb` and the planet textures work in folder mode as well
as from a `.v12pak`. Rebuild the host too whenever `V12.Physics` or
`V12.Gravity` changes; the host keeps its own copies of those assemblies.

## Run

From the monorepo root:

```powershell
$godot = $env:GODOT_EXE
if (-not $godot) { $godot = $env:GODOT }
if (-not $godot) { $godot = (Get-Command godot -ErrorAction Stop).Source }
& $godot --path "NovaV2\NovaV2.Host" `
  -- --xr-mode off
```

The host's default gamepak folder starts `Space Flight` automatically. The host
skips its demo world and demo UI when a gamepak is present, so the space scene
is clean.

If a gamepak reports `FileNotFoundException` for `V12.Gravity` or
`V12.Physics`, rebuild `NovaV2.Host`. The host keeps its own copies of those
assemblies; the gamepak loader now probes the host output, but a host built
before the new project references will not have the DLLs at all.

## Package it with `vcsdk build -r novav2`

Refresh the NovaV2 renderer once after changing `NovaV2.Host`, `V12.Physics` or
`V12.Gravity`:

```powershell
powershell -NoProfile -File tools\install-novav2-renderer.ps1
```

Then build the gamepak and its host:

```powershell
vcsdk build V12-Samples\SpaceFlight -r novav2
```

If the global `vcsdk` tool is not installed, use the checkout:

```powershell
dotnet run --project V12-Sdk\V12.Sdk.csproj -- build V12-Samples\SpaceFlight -r novav2
```

That produces a self-contained folder under `V12-Samples/SpaceFlight/bin/`:

```text
SpaceFlight.exe
SpaceFlight.v12pak
data_NovaV2.Host_windows_x86_64/
renderer.json
```

Run `SpaceFlight.exe -- --xr-mode off`. The NovaV2 host finds the sibling pak
automatically.

If Godot's Vulkan driver crashes on your machine, try the compatibility
renderer:

```powershell
# $godot is set in the Run block above; from the monorepo root:
& $godot --path "NovaV2\NovaV2.Host" `
  --rendering-method gl_compatibility --rendering-driver opengl3 `
  -- --xr-mode off
```

The OpenXR loader errors on startup are harmless when no headset is connected;
the host falls back to flat rendering.

## Linux audio

The audio backend talks to ALSA through OwnAudioSharp. If the log says the engine
is running but the music and thrusters are silent, check which output it opened:
ALSA's `null` PCM ("Discard all samples ...") accepts everything and plays
nothing. Make sure PipeWire or PulseAudio is actually running (`pactl info` or
`wpctl status`), and pass a real device when the system default cannot open:

```bash
./SpaceFlight -- --xr-mode off --audio-device pipewire
```

`--audio-device` accepts a case-insensitive substring of an ALSA device name;
`aplay -L` lists them. The startup log warns when the chosen output is a null
sink and prints what was enumerated.

## Tuning

The solar system is assembled from independent point-mass
`GravitySourceComponent`s. Each one carries an authored `SphereOfInfluence`, and
the physics field uses the smallest containing frame instead of summing every
source. Inside a frame only the local body's two-body pull acts, plus the local
body's scripted frame acceleration. That last term matters because the planets
are kinematic: a scripted circular track accelerates toward its primary, but the
physics backend never integrates it. Without the frame term a ship inside
Earth's SOI would keep a world-space tangent velocity and drift outward instead
of staying with the planet. The field deliberately omits ancestor tidal
gradients, because the projected conic, reset speed and telemetry all use the
local `mu`; in this compressed system the tidal term would be large enough to
make the drawn path and the real trajectory disagree. Outside every SOI only
root sources (`SOI == 0`, the Sun here) act. A field with no authored SOIs still
sums every source, so older scenes keep their behaviour.

The sample's SOIs are gameplay bubbles sized between the compressed orbits, not
literal Hill spheres. Radius and surface gravity set each body's `mu`; the
authored SOI decides which frame the ship is in. Atmosphere, oblateness or a
different falloff would go in `V12.Gravity` and the `GravitySource` snapshot
passed to the physics integrator.

## credits

assets for textures came from

planets: https://www.solarsystemscope.com/textures
rocket: https://sketchfab.com/3d-models/low-poly-rocket-ship-89e69040a4874e789bd8d07f8b94d29a
skybox: https://sketchfab.com/3d-models/free-skybox-space-nebula-fa5c19c4f7cc4525a24b99425bd520c8
(the equirectangular panorama in `Assets/skybox_space.jpg` is the sky texture
from that model, extracted from `SourceAssets/skyboxspace.glb`)

spaceflight.mp3: CC0 by charlie santana
thruster-loop.mp3: https://pixabay.com/sound-effects/technology-thruster-loop-562715/
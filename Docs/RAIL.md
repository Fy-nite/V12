# Rail vehicles

`V12.Vehicle.Rail` (inside `V12.Vehicle`) is the generic guided-vehicle layer:
rails, dynamic carriages and a drivable motor. It is not train-specific. A
track is a curve that any dynamic body can be guided along, so the same pieces
cover trains, trams, subways, monorails, ski lifts, coaster cars and other
rail-bound rides.

The design rule is: **the rail is a frame field, and a carrier is a real
dynamic physics body guided onto it with capped forces.** Nothing is teleported
along the path. That is what makes derailing free: when the rails can no longer
supply the force a wheelset needs, the flange climbs, guidance stops, and the
carriage falls and tumbles as an ordinary rigid body.

```text
RailTrackComponent (RailPath: Bezier/straight, arc-length, editable)
        │  Sample(s) / Project(point, hint) -> frame
        ▼
RailCarrierComponent (dynamic body + collider, virtual wheelsets)
        │  lateral + rail-side normal spring-dampers, force caps
        │  traction / brake / rolling resistance from RailMotorComponent
        ▼
IPhysicsBackend (AddForce / AddTorque on the real bodies)
        │
RailCouplerComponent -> IPhysicsBackend.CreateBallSocketServo between carriages
```

## Quick start

```csharp
using V12.Vehicle.Rail;

// A 60 m radius loop with generated rails and sleepers.
RailTrackComponent loop = world.SpawnRailLoop("MainLoop", Vector3.Zero, radius: 60f, segments: 12);

// A locomotive and two coaches, coupled and placed 10 m along the loop.
RailTrainInstance train = world.SpawnTrain(loop, startDistance: 10f, name: "Express");
```

The lead carriage has a `RailMotorComponent` and a `DriverSeat` child. Put the
shared seat controller on the player and they can walk up and drive it:

```csharp
player.AddComponent(new VehicleSeatController()); // F enters the nearest seat (leave RequireVehicle false for trains)
```

Controls while seated are the usual vehicle intent: W throttle, S brake (hold at
a stop to reverse), Space handbrake. An unmanned motor is a parking brake: it
ignores throttle and holds the train on the grade up to wheel/rail adhesion.

Build a track from points instead of a loop:

```csharp
RailTrackComponent track = world.SpawnRailTrack(
    "TramLine",
    new[] { new Vector3(0, 0, 0), new Vector3(40, 0, -30), new Vector3(90, 0, -35) },
    closed: false,
    smooth: true,
    gauge: 1.435f);
```

`SpawnRailTrack` with `smooth: true` gives the points Catmull-Rom-style cubic
Bezier handles; `smooth: false` makes every segment straight.

## Pieces

| Type | On | Role |
|---|---|---|
| `RailTrackComponent` | track root | Owns the compiled `RailPath` from child rail points. `Sample`, `Project`, `ProjectGlobal`, `Length`, `Version`, `Closed`, `Gauge`, `InvalidatePath()`. |
| `RailPointComponent` | children of the track | One authoring point: position (element transform), `TangentIn` / `TangentOut` Bezier handles, `RollDegrees`. |
| `RailCarrierComponent` | root of each carriage | Guides one dynamic body on a track. Guide children, tuning, `S`, `ForwardSpeed`, `SpeedKph`, `IsDerailed`, `DerailReason`, `LateralDemand`, `TotalLoad`, `AdhesionUsage`, `PlaceOnTrack(s)`, `Rerail()`, `Derail()`, `Derailed` / `Rerailled` events. |
| `RailGuidePointComponent` | children of a carriage | Marks one virtual wheelset at that child's local position. With none, two are derived from the collider box. |
| `RailMotorComponent` | carriage root next to the carrier | Samples an `IVehicleInputSource`, turns it into drive/brake force, adds a driver seat gate. Read by the carrier, not ticked by the world. |
| `RailCouplerComponent` | each carriage | Front/back anchors and the ball-socket link to the carriage ahead; breaks beyond `BreakDistance`. |
| `RailConsistComponent` | lead carriage | Optional grouping: `Members`, `Lead`, `CarCount`, `IsAnyDerailed`, `SpeedKph`, `RerailAll()`. |
| `RailTrackRenderComponent` | track root | Sweeps generated rail geometry along the track and rebuilds it when the track is edited. |
| `RailGuideDynamics` | (pure class) | The guidance and traction simulation. No components: hand it a backend, body, path and command. |
| `RailPath` | (pure class) | Compiled curve with arc-length sampling and projection. |

All components appear in the editor/WorldML through their `[ComponentEntry]`
attributes under the `PHYSICS` category.

## Building a track or a train

### Builders

```csharp
// Loop with cubic Bezier handles sized for the segment count.
world.SpawnRailLoop(name, center, radius, segments = 8, gauge = 1.435f, sleeperSpacing = 0.8f);

// Open or closed path through points; smooth adds Bezier handles.
world.SpawnRailTrack(name, points, closed, smooth = false, gauge = 1.435f, sleeperSpacing = 0.8f);

// One dynamic carriage.
RailCarriageInstance car = world.SpawnCarriage(preset, track, distance, name = null, couplerGap = 0.5f);

// A whole coupled train (defaults to Loco + Coach + Coach).
RailTrainInstance train = world.SpawnTrain(track, startDistance, cars = null, name = "Train", couplerGap = 0.5f);
```

`SpawnCarriage` makes a dynamic body (a root element in builder output; the
physics layer also supports nested bodies, so a hand-authored carriage may sit
under a consist group element) with a box collider, a visual body
box, two guide points at the bottom under the bogies, a coupler, and (when the
preset has them) a motor and driver seat. Carriage presets live in
`RailCarriagePreset`:

| Preset | Size (W×H×L) | Mass | Bogies at ±Z | Motor | Notes |
|---|---|---|---|---|---|
| `Loco` | 2.9 × 3.3 × 16 m | 80 t | 5.0 m | 200 kN, 1.6 MW, 33 m/s | Driver seat, steel adhesion 0.22 |
| `Coach` | 2.8 × 3.0 × 14 m | 30 t | 4.6 m | none | Free-rolling |
| `Tram` | 2.4 × 3.0 × 18 m | 35 t | 5.6 m | 80 kN, 0.5 MW, 16 m/s | Driver seat |

Author a preset by constructing a `RailCarriagePreset` with your own sizes,
mass, adhesion, motor numbers and colour. A carriage with no motor is a free
carrier: it coasts, follows the rail and can be coupled.

### Spawn relaxation

Cars are placed on the rail with **two-point chord placement**: each bogie sits
on the frame at its own distance along the track and the body aligns with the
chord between them, so a long carriage does not start tangent to the middle of
a curve with both bogies hanging off it. Because a ball-socket coupler has zero
rest length and different car lengths overhang a curve differently,
`SpawnTrain` then relaxes the coupled poses so every pair of coupler anchors
starts coincident. Without that step the joint would yank the cars together on
the first tick.

## Rail geometry and live editing

`RailTrackComponent` compiles the direct children that carry
`RailPointComponent`, in child order:

- Each point is an ordinary element; its `WorldTransform` position is the point.
- `TangentIn` and `TangentOut` are Bezier handles as offsets from the point in
  the point element's local space. Both zero on an unrotated point makes the
  adjacent segments straight lines between positions. Rotating a point yaws/
  pitches these handles, and a rotated point also derives any handle left at
  zero from its forward axis (a third of the segment chord): duplicating
  points in order and rotating each element bends the track by orientation
  alone - pitch climbs/dives, yaw steers - which is the natural way to lay
  out a coaster drop or loop top-to-bottom. Explicit non-zero handles always
  override the derived ones for advanced curve work.
- The point element's rotation also banks the track: its world Y axis is the
  frame up hint at that point (projected perpendicular to the tangent and
  interpolated along the segment), so rolling a point around the track
  direction tilts the rail frame there even with zero handles.
- `RollDegrees` adds bank on top of the orientation hint around the track
  tangent; roll is interpolated along the segment. This is what will let
  banked curves and inversions work.
- `Closed` connects the last point back to the first.
- `Gauge` is the nominal rail spacing; it also drives the generated mesh and
  the default carrier gauge.

`RailPath` flattens each segment into a uniform-in-`t` chord table (about 25 cm
per entry) and accumulates arc length. `Sample(s)` is therefore a binary search
plus exact curve evaluation: constant distance per `s` regardless of control
point spacing. `Project(point, hint, hintWindow)` finds the nearest curve point,
refining the nearest table entry with a ternary search; the optional `hint` and
window keep a carrier on its own branch where a track crosses over itself.

### Editing while the game runs

`RailTrackComponent` checks its authored points every access (`Update` and
`Path` both call it). Move a point element, change its handles or roll, and the
next access rebuilds the path and increments `Version`. Consumers pick it up:

```csharp
RailPointComponent point = somePointElement.GetComponent<RailPointComponent>()!;
TRS transform = somePointElement.LocalTransform;
transform.Position += new Vector3(8f, 0f, 0f);
somePointElement.LocalTransform = transform;
// Next tick: track.Version increased, the swept mesh is regenerated, and any
// carrier on the rail follows the new curve (and derails if the edit made the
// curve too tight for its speed).
```

### Generated rail mesh

`RailTrackRenderComponent` sits on the track root and creates a `RailMesh` child
with a `MeshComponent` (`Shape = Custom`), `MeshRendererComponent` and a dark
steel material. It samples the path at `SampleSpacing` metres and sweeps:

- `DoubleRail = true`: two rails at `±Gauge/2`, each `RailWidth` wide and
  `RailHeight` tall, with their **top on the path contact line** so the body
  bottom sits on the visible rail.
- `DoubleRail = false`: one centred beam `BeamWidth` wide. Use this for a
  monorail or cable look.
- `SleeperSpacing > 0` (with `DoubleRail`): cross sleepers of `SleeperDepth`,
  `SleeperHeight` and `SleeperOverhang` below the rails.

Every change to the track version or to the render component's settings
regenerates the whole mesh. That is fine for ordinary layouts; very long tracks
or per-frame edits may want chunked rebuilds later.

## Guidance and derailing

Each `RailGuidePointComponent` is a virtual wheelset. Per tick, on the
simulating peer, `RailGuideDynamics.Step` does this for every wheelset:

1. Project the wheelset's world point onto the rail (with continuity hint) and
   read the frame there.
2. **Normal contacts:** two rail-side spring-dampers at `±Gauge/2` carrying a
   preload equal to the body's weight share. The preload means the carrier floats
   at its placed height instead of sagging at spawn, and differential side
   deflection gives roll and pitch stability. A single-beam guide (`Gauge = 0`)
   uses one contact with double stiffness plus an explicit roll servo toward
   the frame up vector.
3. **Lateral guidance:** a spring-damper centres the wheelset between the
   flanges. The lateral force is capped at
   `DerailRatio × wheelset normal load` (a simplified Nadal flange-climb
   criterion).
4. If any wheelset asks for more lateral force than its cap, or needs more
   downward hold than `MaxDownForce` (an upstop/retaining wheel limit), the
   carrier **derails**: `IsDerailed` becomes true, `DerailReason` is
   `LateralForce`, `LostContact` or `Scripted`, the `Derailed` event fires, and
   no guidance forces are applied from then on. The body keeps its existing
   collider and collides with the world normally.
5. Only after every wheelset passes do the forces get applied to the body, so a
   derail tick never leaves half a set of guidance forces behind.

Traction and braking come after guidance, distributed over the wheelsets and
capped per wheelset by `Adhesion × its load`:

- drive force along each wheelset's tangent, capped by motor profile;
- brake force opposing travel, capped so braking cannot reverse the train in one
  tick;
- near zero speed, a held brake becomes a **static hold**: it cancels the
  gravity component along the track (up to brake force and adhesion), which is
  why a parked train stays on a grade;
- rolling resistance and quadratic drag always oppose travel.

Tuning: `RailGuideSettings.ForMass(mass, guidePointCount, gauge)` builds a
mass-consistent set (normal mode about 14 rad/s per side contact, about 5 cm of
sag; lateral mode about 5 rad/s, damping ratio 0.7; derail ratio 1.0; steel
adhesion 0.22; drag scales with mass). `RailCarrierComponent` builds that set
from the body's rigid-body mass and exposes `Adhesion` and `DerailRatio` as
live-editable overrides. For custom tuning edit `carrier.Dynamics.Settings`
(after the first tick has built it).

Recovery:

```csharp
carrier.Rerail();            // back on the rail at the nearest point, at rest
carrier.Rerail(distance: 42f); // at a chosen point along the track
train.Consist.RerailAll();   // every derailed member of the consist
carrier.PlaceOnTrack(10f);   // spawn/reset placement; clears derail state
```

`Rerail`/`PlaceOnTrack` write the element pose immediately and the body pose
when it exists, so they work whether called before or after the body spawns.

## Driving and cab controls

`RailMotorComponent` reuses the shared `IVehicleInputSource` /
`VehicleIntent` pipeline:

- Default: `DesktopVehicleInputSource` (W/S throttle and brake, Space
  handbrake, gamepad triggers/left stick via the same actions).
- Replace with `motor.SetInputSource(new RemoteVehicleInputSource())`, a
  scripted source, or any custom `IVehicleInputSource`. Input sources never
  move the body; they only write an intent.
- `RequiresDriver` (default true) gates throttle on the `DriverSeat` child named
  by `DriverSeatName`. When empty, `BrakeWhenEmpty` applies the parking brake
  (no reverse mapping, no throttle).
- Holding brake near a stop maps to reverse, matching the car drivetrain, up to
  `ReverseSpeed`.
- Profile: `MaxTractiveForce`, `MaxPower` (force is capped at `power / speed`),
  `MaxSpeed`, `MaxBrakeForce`, `ReverseSpeed`.

A cab, lever or dashboard is deliberately thin: buttons and levers can become
an input source (or write a `RemoteVehicleInputSource`), and readouts pull the
public telemetry off the carrier and motor:

| Readout | Where |
|---|---|
| Speed / direction | `carrier.ForwardSpeed`, `carrier.SpeedKph`, `consist.SpeedKph` |
| Throttle, brake, reversing | `motor.Throttle`, `motor.Brake`, `motor.IsReversing` |
| Drive actually delivered, adhesion saturation | `carrier.AppliedDriveForce`, `carrier.AdhesionUsage` |
| Wheelset load, lateral demand | `carrier.TotalLoad`, `carrier.LateralDemand` |
| Derail state | `carrier.IsDerailed`, `carrier.DerailReason`, `consist.IsAnyDerailed` |
| Distance along the track | `carrier.S`, `track.Length` |

## Coupling and consists

`RailCouplerComponent` on each carriage has `FrontAnchor` and `RearAnchor` in
local space and references the carriage ahead through `FrontPartner` (direct)
or `FrontPartnerName` (by element name). Only the **front** link of each
carriage creates the joint: it calls `IPhysicsBackend.CreateBallSocketServo`
between its own `FrontAnchor` and the partner's `RearAnchor`. A ball socket is a
free three-axis hinge, which suits train and tram couplers.

- Defaults: `Frequency = 4 Hz`, `DampingRatio = 1`, `MaximumForce = 120 kN`,
  `BreakDistance = 0.45 m`. The force cap is what a coupling can use to drag a
  neighbour; the break distance is how far the anchors may drift before the
  joint is removed.
- `IsCoupled`, `FrontBroken`, `Coupled` and `Broken` events let a game react.
  `Uncouple()` removes the joint and marks the coupling broken.
- The builder places anchors at **rail height** (`-halfHeight`), not body-centre
  height, so carriages of different heights couple without a vertical pull.
- A derailed carriage stops receiving guidance while its coupler still holds
  the neighbours; once the anchors separate past `BreakDistance` the joint
  snaps and the rest of the train continues without it.
- The builder uses a zero-rest-length ball socket, so coupled anchors coincide
  at rest. `couplerGap` is the visible gap between car bodies, achieved by
  offsetting both anchors into the gap by half its width.

`RailConsistComponent` is an optional handle on the lead carriage holding the
ordered `Members` list (builder fills it). It reads `IsAnyDerailed`/`DerailCount`,
takes `SpeedKph` from the lead and can `RerailAll()`.

## Other guided vehicles

- **Tram / subway**: `RailCarriagePreset.Tram`, or a custom preset with lower
  `MaxSpeed`, more `MaxTractiveForce`, rubber-tyre adhesion if desired. Put a
  motor on as many carriages as you want; each one applies its own traction.
- **Monorail**: author the track with `gauge: 0f`, set
  `render.DoubleRail = false`, `render.SleeperSpacing = 0`, and tune
  `render.BeamWidth`. With gauge 0 the carrier automatically switches to the
  single-beam guide with the roll servo, and one guide point at the centre is
  enough.
- **Ski lift / cable car**: a `SpawnRailTrack(..., smooth: true, gauge: 0f)` for
  the cable, a narrow carriage with a single guide point and no motor; it hangs
  from the cable frame and stays upright through the roll servo. Drive it by
  script (moving the track or an input source) or give it a small motor.
- **Coaster / launch ride**: a banked path (set `RollDegrees` on points) and an
  unpowered or motorised carriage. Uphill crests are limited by `MaxDownForce`
  (the upstop wheel's hold) and tight fast curves by `DerailRatio`, so
  derailing happens at the same physical edges a real coaster would.

## Demo

`V12-Samples/TrainDemo` is the drivable sample: a dusk station beside a big,
elevated, wavy loop (32 smooth control points, about 400 m across with three
broad hills and a secondary swell), support pillars, a platform the player
spawns on within reach of the locomotive cab, and a coupled locomotive plus two
coaches with a telemetry HUD. `T` returns the train to the station and re-links
the couplers. Build and run commands are in its
[README](../V12-Samples/TrainDemo/README.md).

## Multiplayer note

Guidance and coupler creation use the default `Simulator` component scope, so
only the peer simulating a carriage computes its rail forces and joints; the
bodies themselves are ordinary dynamic root bodies that follow V12's normal
per-element physics replication. Drive input is an `IVehicleInputSource`, so a
remote player can send intent through `RemoteVehicleInputSource` the same way
as a car. A game that delegates a train to a client driver should apply its
usual per-element authority claim to the lead carriage and its Uid.

## Limits and next steps

- Rail tracks are single paths. There is no switch/junction graph yet; a branch
  is a separate `RailTrackComponent` and re-targeting a carrier is done by
  assigning `carrier.SetTrack(...)` (or `TrackName`) plus `PlaceOnTrack`.
- Visuals from the builder are plain body boxes. Wheels/bogies are not rendered
  or spun; a rail carriage does not use the car's `WheelComponent` visuals.
- `RailTrackRenderComponent` regenerates the full mesh on every edit. Chunked
  or incremental rebuilding is a later optimisation for very large editable
  tracks; no static collider is generated for rail geometry (carriers are guided
  by forces, so the mesh is for players and other physics objects to see/touch
  only if a game adds its own colliders).
- `RailCarrierComponent` is not an `ILodFocusAnchor` yet, so a voxel planet does
  not pin terrain detail to a train the way it does to a car.
- Car bodies are rigid boxes; there is no articulation between sections.

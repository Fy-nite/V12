# Vehicles

`V12.Vehicle` is the raycast-suspension vehicle package for V12. It gives a
game wheels, suspension, tire and surface grip, a drivetrain, a driver seat and
one-call builders. It composes with the player rig instead of replacing it.

The package depends on `V12-Engine`, `V12.Physics` and `V12.Basic`. It never
references a renderer, Prowl, Godot, MonoGame or the editor.

```text
IVehicleInputSource -> VehicleIntent -> IVehicleDrivetrain
  -> VehicleDynamics (raycast suspension + tire forces) -> chassis IPhysicsBody
  -> WheelComponent elements (visual pose)
```

## Quick start

```csharp
world.SpawnVehicle(VehiclePreset.Sport, new Vector3(0f, 0f, 8f));
```

That creates a root dynamic chassis, four visual wheels, an open cockpit and a
driver seat. The chassis carries `VehicleComponent`; every wheel is a child
element with `WheelComponent`; the seat is a child with `SeatComponent`.

The same car also exists as an editor asset: `V12-Packs/AcmeVehicles` carries a
baked `acme.sedan` prefab with the builder's values already resolved, so an
editor project can place it without a `SpawnVehicle` call. `tools/PrefabBaker`
regenerates it from the preset; see that pack's README.

To author by hand:

```xml
<Element name="Car">
  <Component type="RigidBodyComponent" Mass="1350" CanSleep="False" />
  <Component type="ColliderComponent" Shape="Box" Width="1.9" Height="1.2" Depth="4.4" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" GravityScale="1" />
  <Component type="VehicleComponent" TirePreset="street" TransmissionPreset="street5"
             MaxSteerAngle="34" HighSpeedSteerAngle="12" />

  <Element name="WheelFL">
    <Component type="WheelComponent" TirePreset="street" Steerable="True" Axle="0"
               DriveShare="0" BrakeShare="0.3"
               SuspensionLength="0.38" SuspensionTravel="0.22"
               SpringRate="38000" DamperRate="4200">
      <!-- Vector3 properties use a child block, not a comma string. -->
      <Mount X="-0.78" Y="-0.57" Z="-1.32" />
    </Component>
  </Element>
  <!-- WheelFR, WheelRL, WheelRR, DriverSeat -->
</Element>
```

A `SeatComponent` on the child named `DriverSeat` is optional; a car without a
seat can still be driven by setting `RequiresDriver="False"` and supplying a
custom or remote input source.

`VehicleComponent` finds every wheel element below it on its first tick. Call
`RebuildWheels()` after adding or removing a wheel at runtime, or after changing
a wheel's authored data (tire preset, spring rate, mount) from code.

### Voxel planets

A car is an engine `ILodFocusAnchor`, so on a `VoxelPlanetComponent` it keeps a
tight level-0 ring around itself even when the camera is not riding it (a
spectator view, a free camera, another player's screen). Terrain and static
colliders under the car follow it without any game code.
`LodFocusRadius` overrides the radius in metres; zero uses the planet's
`AnchorDetailDistance` default (two chunk sizes). The full guide, including
anchors for non-vehicle elements, is in
[`LOD_FOCUS_ANCHORS.md`](LOD_FOCUS_ANCHORS.md).

## Pieces

| Type | Role |
|---|---|
| `VehicleComponent` | Composition root: input, drivetrain, wheels, seat gate, telemetry. |
| `WheelComponent` | One wheel: mount, radius, suspension spring/damper, steer/drive/brake share, tire preset. |
| `SurfaceZoneComponent` | Declares the ground element's surface (`ice`, `rubber`, `grass`, ...). |
| `VehicleDynamics` | Pure simulation: raycasts, spring-damper, tire forces, anti-roll, aero. Testable without a scene. |
| `IVehicleInputSource` | Produces `VehicleIntent`; desktop/pad, null or remote. |
| `IVehicleDrivetrain` | Engine and gearbox; `AutomaticDrivetrain` ships with presets. |
| `SeatComponent` | `V12.Basic` seat that anchors a `PlayerRigComponent` to a carrier. |
| `VehicleSeatController` | Player-side entry: nearest or aimed-at seat, key and/or named action, enter and leave. |

## Presets

Tires (`TirePresets`): `street`, `sport`, `slick`, `drift`, `offroad`,
`allterrain`, `ice`, `drag`, `eco`.

Surfaces (`SurfacePresets`): `asphalt`, `concrete`, `rubber`, `grass`, `dirt`,
`gravel`, `sand`, `snow`, `ice`, `slippery`, `metal`, `wood`.

Transmissions (`TransmissionPresets`): `street5`, `race6`, `buggy4`,
`electric`, `kart`.

Vehicle builders (`VehiclePreset`): `Sedan`, `Sport`, `Drift`, `Buggy`, `Kart`,
`Van`. Each one sets chassis dimensions, mass, wheelbase, track, spring rates,
tire, engine, drive layout, steering and paint.

`MountY` is the centre-of-gravity knob. It defaults to the bottom of the chassis
box, which suits a body that sits high on its springs; raising it moves the mass
down toward the road and raises the cornering level that tips the car over. The
`Sedan` ships with `MountY = -0.30` and a `1.68` m track, which tips at 0.86 g:
the tyres let go before the car goes over. Ride height, wheel hubs, spawn height
and the seat all follow from the mounts, so nothing else needs retuning.

The effective grip is:

```text
tire.PeakFriction * surface.Friction * wheel.GripScale
```

so the same tire is not magic on ice, and a rubber mat is better than dry
asphalt. A surface zone registers the ground physics body in the shared
`VehicleSurfaceCatalog`, so a patch only needs the component; the wheel does
not scan the world.

## Suspension and tires

Each wheel casts from its mount along the chassis down axis, ignoring its own
chassis body. A spring-damper along the chassis up axis holds the car up, and a
friction-limited force acts at the contact patch:

- lateral force saturates at the tire's peak slip speed and the friction circle;
- drive and brake share the remaining longitudinal capacity, so a cornering car
  cannot also pull like a dragster;
- the handbrake cuts rear lateral grip and adds brake force;
- rolling resistance comes from the tire plus the surface;
- anti-roll stiffness transfers load across wheels that share an `Axle`;
- downforce and drag scale with speed squared.

All force is applied with a torque about the body centre, so the car pitches,
rolls and transfers load naturally.

## Driver seat

`SeatComponent` is in `V12.Basic`, not the vehicle package, so it also works on
a bench, a boat or a train. `TryEnter(rig)`:

1. saves the current motion mode;
2. suspends the rig's `PhysicsBodyComponent` (the backend body is released, so
   a housed capsule cannot push its carrier);
3. switches the rig to `SeatMotionMode`;
4. anchors the body to the seat with an absolute `PlayerCommand`;
5. raises `Entered`.

`Exit()` places the body beside the seat, restores the previous mode, resumes
physics and raises `Exited`. The body is recreated from the element transform on
the next physics tick.

The seated mode carries the seat's full orientation, so the desktop camera and
XR origin pitch and roll with the car. Look input turns the rider's head within
`ViewYawLimit` without turning the carrier.

The vehicle's `DriverSeatName` (default `DriverSeat`) selects the seat. An empty
car ignores throttle when `RequiresDriver` is true and can hold the brake with
`BrakeWhenEmpty`.

### Entering a seat from gameplay

`VehicleSeatController` is the reusable entry handler: put it on the player
element (or on the rig element) and it enters the nearest unoccupied seat within
`Reach` on the seat key (default `F`, pad `Y`) and leaves on the same key.

```csharp
player.AddComponent(new VehicleSeatController());
```

Two authoring options change *which* seat a press picks:

| Property | Default | Meaning |
|---|---|---|
| `SeatKey` | `F` | Keyboard key that toggles the seat |
| `ActionName` | `""` (off) | Logical action bound next to the key, so the host or the game's action system drives it by name (for example `"interact"`) |
| `RequireAim` | `False` | Only enter a seat on the carrier the player is aiming at; `TryGetNearestSeat` then ignores seats behind the player. Leaving never needs aim |
| `AimRange` | `20` | Length of the aim ray, metres, when `RequireAim` is on |

"Look at the car, press use" comes from binding both a key and a name:

```xml
<Component type="VehicleSeatController" SeatKey="E" ActionName="interact" RequireAim="True" />
```

The aim ray is `ToolAim.PlayerAim` (the tracked hand in XR, the camera on
desktop), the same pose the grabber, lasers and button system use, and it ignores
the player's own body. Because the game owns the action name, one binding change
in the game's input setup retargets every seat in every scene.

`Current`, `CurrentVehicle`, `IsSeated`, `SeatEntered` and `SeatExited` feed a HUD
or a game rule. `TryEnter`, `TryEnterNearest`, `ExitCurrent` and
`TryGetNearestSeat` work from code with no input at all. `RequireVehicle` limits
it to seats on a chassis carrying a `VehicleComponent`; leave it off for benches,
boats and trains. The controller never moves the rig itself:
`SeatComponent.TryEnter` still owns the anchoring and the exit placement.

## Modularity

Swap one of these without touching the rest:

- input: `SetInputSource(new RemoteVehicleInputSource())` or a custom
  `IVehicleInputSource`;
- engine: `SetDrivetrain(new AutomaticDrivetrain("race6"))` or a custom
  `IVehicleDrivetrain`;
- a wheel: edit its `WheelComponent` and call `RebuildWheels()`; set
  `DriveShare`/`BrakeShare` to change the layout;
- surfaces: add `SurfaceZoneComponent` to any ground element;
- a whole car recipe: add a `VehiclePreset`, or call the builder's public
  `AddWheel`/`AddDriverSeat` helpers directly.

## Demo

`V12-Samples/VehicleDemo` is the proving ground. See its
[README](../V12-Samples/VehicleDemo/README.md) for build and run commands.

Controls on foot: WASD move, mouse look, F enter the nearest car, T reset the
cars, right click capture the pointer.

Controls driving: W throttle, S brake/reverse, A/D steer, Space handbrake,
F leave. A gamepad drives the same actions: left stick steer, triggers
throttle/brake, right shoulder or A handbrake, Y seat, D-pad up reset.

## Multiplayer and the simulating user

Vehicles follow V12's per-element authority rule. There is one simulating peer
for the chassis; everyone else applies the result. The package supplies the
pieces so a game does not have to special-case cars.

| Type | Simulation scope | Role |
|---|---|---|
| `VehicleComponent` | `Simulator` | Forces, drivetrain and the local wheel pose |
| `VehicleVisualComponent` | `Replica` | Applies replicated wheel steering, compression and spin |
| `VehicleAuthorityComponent` | `Everywhere` | Claims the car for the local driver and releases it on exit |
| `SurfaceZoneComponent` | `Everywhere` | Registers the ground body's surface on every peer |

`VehicleComponent.OnAttach` adds the visual and authority companions if they are
missing, so builder cars, WorldML cars and code-spawned cars behave the same.

The authority watcher polls the child driver seat. When a local player occupies
it:

- a client asks the host with `SimulationAuthority.Claim` (the same helper the
  grabber uses), then keeps the normal gates: the car ticks, becomes dynamic
  and sends poses only after the grant;
- a solo or host peer already simulates the chassis, so it does not claim;
- leaving the seat calls `Release`, returning the car to the host.

Claiming requires a stable `Uid` on the chassis. `VehicleBuilder` assigns one to
a builder-spawned car. A WorldML car must carry `uid="..."`; an element without
one cannot be delegated. Spawn networked cars on the host (or author stable
Uids in the world file), not independently on each client.

Replica wheels use `[Sync]` visual fields at 20 Hz: one steering angle, four
suspension compressions and one absolute spin angle. Absolute values mean a
lost packet cannot make a wheel drift or spin the wrong way, and the lower rate
keeps float-per-tick suspension motion out of the sync channel. A denied claim
is simply never answered; the first claim wins, matching the grabber.

Host policy is still game policy: a host player entering a client-owned car, or
a host that wants to force-reclaim, can call `AssignSimulatingUser` /
`ReleaseSimulatingUser` through its own session. The package does not impose
authorization rules.

## Rail vehicles

Trains, trams, monorails, ski lifts and other rail-bound rides live in the same
package under `V12.Vehicle.Rail`. A rail is a compiled Bezier/straight path
with an optional generated mesh; a carriage is a dynamic body held to it by
capped wheelset forces, so it derails when the rails cannot hold it. The layer
also has ball-socket couplers and a drivable motor that reuses
`IVehicleInputSource` and `VehicleIntent`. Start with `world.SpawnRailLoop` and
`world.SpawnTrain` (see [`RAIL.md`](RAIL.md) for the full guide).

## Limits and next steps

- The model is a raycast car. It does not do tire deformation, contact-patch
  temperature, per-wheel terrain meshes or a soft-body chassis.
- Wheels are visual on a simulated chassis. A replica vehicle does not animate
  its wheels; a presentation-only wheel follower is the next multiplayer step.
- Ground contact is a ray per wheel; a wall or a steep ledge can miss the tire.
- A custom `IPhysicsBackend` should override the `Raycast(ray, ignoreBody, out hit)`
  overload. The default fallback cannot exclude the chassis, and a wheel probe
  that starts inside the chassis would see it at zero distance.
- The drivetrain is automatic. A manual gearbox is a custom
  `IVehicleDrivetrain`, not a mode inside `VehicleComponent`.
- A parked car holds on a slope through static hold in the tire model: brake or
  handbrake capacity cancels gravity along the contact plane while the wheels
  are at rest, and sideways static grip resists the lateral component. On a
  slope steeper than the tire friction or brake force can hold, it still slides.

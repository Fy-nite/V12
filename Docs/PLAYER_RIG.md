# Player rig

One local player, one intent pipeline, one transform write. This is the shared
player controller samples and games should use instead of each script binding its
own actions and moving its own body.

```text
IPlayerInputSource -> PlayerIntent -> IPlayerMotionMode
                   -> PlayerCommand -> IPlayerBodyStep -> PlayerBody -> element
```

`PlayerBody` is only written by the body step. A mode returns a
`PlayerCommand` and never teleports the element. For a physics body the physics
system owns the element transform, so the rig writes it only for a kinematic
step (`IPlayerBodyStep.WritesBodyTransform`).

## Quick start: a working player

The shortest complete desktop player is a floor element with the view rig and a
camera, plus a separate body element with the collider, physics body and rig:

```xml
<Element name="Player">
  <LocalTransform>
    <Position>0,0,2</Position>
  </LocalTransform>
  <Component type="PlayerViewRigComponent" BodyElementName="PlayerBody"
             EyeHeight="1.6" FloorOffset="0.9" />
  <Element name="DesktopCamera">
    <Component type="CameraComponent" Projection="Perspective" Fov="70"
               NearClip="0.05" FarClip="160" IsCurrent="True" />
  </Element>
</Element>

<Element name="PlayerBody">
  <LocalTransform>
    <Position>0,0.9,2</Position>
  </LocalTransform>
  <Component type="RigidBodyComponent" Mass="1" GravityScale="1"
             LinearDamping="0" AngularDamping="0" CanSleep="False" />
  <Component type="ColliderComponent" Shape="Capsule" Width="0.7" Height="1.8"
             Depth="0.7" IsTrigger="False" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" GravityScale="1"
             LockRotation="True" GroundProbeDistance="1" />
  <Component type="PlayerRigComponent" PhysicsBody="True" AutoInput="True" Walk="True"
             MoveSpeed="4.2" JumpSpeed="5.2" LookSpeed="2.4"
             MouseSensitivity="0.0024" />
</Element>
```

Why every line is there:

- `PlayerViewRigComponent` owns the desktop camera and follows the body. Without
  it a physics rig has no camera and never applies yaw or pitch.
- `PlayerBody` is written by the physics system; the rig does not write it for
  a physics step. It may sit at the root or nested under a rigid parent (see
  [The body can be nested](#the-body-can-be-nested)).
- The capsule centre sits at half its height (`0.9`), so its bottom rests on the
  ground at `Y=0`.
- `GroundProbeDistance` is what makes `IsOnFloor` true on a dynamic body. Without
  it the player cannot jump and uses the air acceleration.
- `AutoInput` picks XR when the host reports tracking, desktop otherwise. Use
  `DesktopInput="True"` for a desktop-only build or `XrInput="True"` for XR-only.
  One source is chosen; the flags are not additive.
- `MouseSensitivity` is radians per pixel. `LookSpeed` only affects stick and
  arrow-key look, not the mouse.

With the desktop source: WASD moves, mouse looks, Space jumps, Shift sprints,
right mouse captures the pointer, Escape releases it, and Back resets. The view
rig binds capture and reset; the host releases capture on focus loss.

For every property, default and unit, see
[`COMPONENT_REFERENCE.md`](COMPONENT_REFERENCE.md#player).

## Pieces

| Type | Role |
|---|---|
| `PlayerRigComponent` | Composition root. Owns the intent, the body, one source, one mode and one body step. |
| `PlayerViewRigComponent` | Presentation for a split player: desktop camera, XR origin, room-scale travel, hands and hand visibility. Never writes the body. |
| `PlayerIntent` | Move, look, jump, sprint, grab, interact. Intent only. |
| `PlayerCommand` | Desired velocity, force, impulse, position offset, absolute seat pose, jump. What a mode asks for. |
| `PlayerBody` | Position, velocity, yaw or full orientation, grounded. The body step writes it. |
| `SeatComponent` | Anchors a rig to a carrier (a car, bench or boat); suspends physics while occupied. |
| `SeatMotionMode` | Seated base motion. Emits the seat pose as an absolute command and turns the rider's head. |
| `IPlayerInputSource` | Produces intent. Never moves the body. |
| `IPlayerMotionMode` | Exclusive base motion. Enter, tick, exit. Emits a command. |
| `IPlayerBodyStep` | Kinematic or physics integration. The only writer of the body position. |
| `PlayerContext` | Root, owner element and delta time handed to sources and modes. |

## Usage

The quick start above is the complete desktop physics player. The other shapes:

**Kinematic XR player.** No physics body or collider is needed; the kinematic
step integrates the walk command directly:

```xml
<Element name="Player">
  <LocalTransform>
    <Position>0,0,0</Position>
  </LocalTransform>
  <Component type="PlayerRigComponent" XrInput="True" Walk="True"
             MoveSpeed="2.2" LookSpeed="1.8" />
  <Element name="XRRig">
    <Component type="XRRootComponent" />
    <Element name="Head"><Component type="XRHeadComponent" /></Element>
    <Element name="LeftHand"><Component type="XRHandComponent" Side="Left" /></Element>
    <Element name="RightHand"><Component type="XRHandComponent" Side="Right" /></Element>
  </Element>
</Element>
```

**Desktop and XR from one scene.** Use the split player from the quick start and
set `AutoInput="True"` on the rig. The view rig keeps the desktop camera and the
XR origin in sync.

Explicit, from code:

```csharp
var rig = new PlayerRigComponent();
rig.SetInputSource(new XrInputSource());
rig.SetMotionMode(new WalkMotionMode { MoveSpeed = 2.2f });
element.AddComponent(rig);
```

`SetInputSource` and `SetMotionMode` replace. `SetMotionMode` calls `Exit` on the
old mode before `Enter` on the new one, so two modes cannot run together.

## WorldML reference

These are the properties `WorldMLParser` can set. The full component catalogue,
including every render, physics and gameplay type, is in
[`COMPONENT_REFERENCE.md`](COMPONENT_REFERENCE.md).

### `PlayerRigComponent`

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `PhysicsBody` | bool | `False` | Drive the owner's `PhysicsBodyComponent`. It must be on the same element. |
| `Walk` | bool | `False` | Create `WalkMotionMode` when no mode is set in code. |
| `XrInput` | bool | `False` | XR controller source. |
| `DesktopInput` | bool | `False` | Keyboard and mouse source. |
| `AutoInput` | bool | `False` | XR when the host reports `XRTrackingService`, desktop otherwise. |
| `NullInput` | bool | `False` | No input, for a server, headless test or cutscene. |
| `MoveSpeed` | float | `3.2` | Walk speed, world units per second. |
| `LookSpeed` | float | `1.6` | Radians per second for stick and arrow-key look. Does not affect the mouse. |
| `MouseSensitivity` | float | `0.0024` | Radians per pixel of mouse travel. |
| `LookDeadzone` | float | `0.22` | XR right-stick rest noise ignored by smooth turn. |
| `PitchLimit` | float | `1.15` | View pitch clamp, radians. |
| `JumpSpeed` | float | `5.0` | Upward speed used for a jump. |
| `FallResetHeight` | float | `-8.0` | Return to spawn when the body falls below this Y. |

Only one source is created. If several input flags are true, the order is
`XrInput`, `DesktopInput`, `AutoInput`, `NullInput`. The source and mode are
copied at attach; changing `MouseSensitivity` in code after the first tick does
not reach the existing source unless you replace it with `SetInputSource`.

### `PlayerViewRigComponent`

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `BodyElementName` | string | `"PlayerBody"` | Element that owns the `PlayerRigComponent`. |
| `DesktopCameraName` | string | `"DesktopCamera"` | Child element carrying the `CameraComponent`. |
| `EyeHeight` | float | `1.6` | Camera height above the floor element. |
| `FloorOffset` | float | `0.9` | Half the capsule height; floor = body Y minus this. |
| `EnableDesktop` | bool | `True` | Apply the desktop camera pose and pitch. |
| `HideHandsOnDesktop` | bool | `True` | Hide `XRHandComponent` children when not in XR. |
| `CaptureToggle` | bool | `True` | Right mouse captures the pointer. The host releases it. |

The view rig finds the body by `BodyElementName` and the camera by
`DesktopCameraName`. It never writes the body; it follows it from
`GameRoot.OnFixedUpdate`.

### `PhysicsBodyComponent`

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `BodyType` | enum | `Dynamic` | `Static`, `Kinematic`, `Dynamic` or `Character`. |
| `GravityScale` | float | `1` | Gravity multiplier when no `RigidBodyComponent` is present. |
| `GroundProbeDistance` | float | `0` | Ground probe length in world units. A dynamic body does not probe unless this is set. Use about half the capsule height plus `0.1`. |
| `LockRotation` | bool | `False` | Keep the body upright and ignore angular motion. |
| `ContinuousKinematicMotion` | bool | `False` | Velocity-driven kinematic body for platforms and planets. |
| `SyncLocomotionVelocity` | bool | `True` | A legacy `LocomotionComponent` writes XZ velocity into this body. |

### `ColliderComponent`

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `Shape` | enum | `Box` | `Box`, `Sphere`, `Capsule`, `Cylinder`, `Plane` or `Custom`. |
| `Width` | float | `1` | X size. For `Sphere` and `Capsule` it is the diameter. |
| `Height` | float | `1` | Y size. For `Capsule` it is the total height. |
| `Depth` | float | `1` | Z size. |
| `IsTrigger` | bool | `False` | Overlap only; no collision response. |

If the element has a `PhysicsBodyComponent` and no collider, the physics system
falls back to a `Box` of `1 x 2 x 1`. Always author the collider you mean.

### `RigidBodyComponent`

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `Mass` | float | `1` | Body mass. |
| `GravityScale` | float | `1` | Gravity multiplier. |
| `LinearDamping` | float | `0` | Linear drag. |
| `AngularDamping` | float | `0` | Angular drag. |
| `IsKinematic` | bool | `False` | Legacy alias. Prefer `PhysicsBodyComponent.BodyType`. |
| `CanSleep` | bool | `True` | Allow the body to sleep at rest. Set `False` for a player. |

### Player gotchas

- **No input flag means an inert rig.** `PlayerRigComponent` does not create a
  source by default. Add `AutoInput`, `DesktopInput`, `XrInput` or `NullInput`.
- **A dynamic body needs a ground probe before it can jump.** Without
  `GroundProbeDistance`, `IsOnFloor` stays false and `Grounded` stays false.
- **A physics rig does not write the element transform.** Add
  `PlayerViewRigComponent` and a camera, or nothing follows the body.
- **The body element is found by name.** It defaults to `"PlayerBody"`. Rename
  the element or set `BodyElementName`.
- **`FloorOffset` is for a separate capsule body.** It is the half-height of the
  capsule centre, so the view rig can put the floor under it. When the rig and
  the view rig share one floor element, set `FloorOffset="0"`; the default `0.9`
  subtracts a capsule that is not there and leaves the camera below the floor.
- **Spawn at the capsule's half-height.** A 1.8 m capsule centred at `Y=0` starts
  half-buried; put its centre at `0.9` on flat ground.
- **Do not add a second mover.** `PlayerRigComponent` and `LocomotionComponent`
  share `ExclusiveGroup = "PlayerMotion"`; the second one fails the load rather
  than competing for the body.
- **A player camera yields to an existing current camera.** `PlayerComponent`
  and `PlayerViewRigComponent` only set `IsCurrent` when no other camera in the
  world is current. If a scene or spectator camera already owns the view, the
  player camera stays off until that camera stops being current (or the view
  names the player camera explicitly).
- **`MouseSensitivity` and `LookSpeed` are different knobs.** The mouse uses
  `MouseSensitivity` (radians per pixel); the stick and arrow keys use
  `LookSpeed` (radians per second).

## Implementing one

Modes, body steps and input sources are plain objects, not `ComponentBase` and
not services. There is **no** `ScriptableWalkSystem` registry: a registry would
let two modes attach to one rig at once, which is exactly the competing-writer
problem this design removes. Instantiate one and assign it.

```csharp
public sealed class DashMode : IPlayerMotionMode
{
    public string Name => "dash";

    public void Enter(in PlayerContext context, ref PlayerBody body) { }

    public void Tick(
        in PlayerContext context,
        in PlayerIntent intent,
        ref PlayerBody body,
        ref PlayerCommand command)
    {
        command.DesiredVelocity = new Vector3(0f, 0f, 12f);
    }

    public void Exit(in PlayerContext context, ref PlayerBody body) { }
}

rig.SetMotionMode(new DashMode());
```

A body step is the same:

```csharp
public sealed class MyBodyStep : IPlayerBodyStep
{
    public void Read(in PlayerContext context, ref PlayerBody body)
    {
        // Pull the backend's current state before the mode runs.
    }

    public void Apply(in PlayerContext context, in PlayerCommand command, ref PlayerBody body)
    {
        // Write the command, integrate, and update the body.
    }
}

rig.BodyStep = new MyBodyStep();
```

An input source implements `IPlayerInputSource.Sample`.

If WorldML needs to choose a mode by name, use a small preset or factory that
constructs the object, not a global service registry. The built-in flags
(`XrInput`, `DesktopInput`, `AutoInput`, `NullInput`, `Walk`, `PhysicsBody`) are
that convenience for the common cases.

The rig and the legacy `LocomotionComponent` both claim
`ComponentEntry.ExclusiveGroup = "PlayerMotion"`. An element cannot hold two of
them, so a half-migrated scene fails at load instead of running two movers. To
migrate, remove the old mover from the element; do not add the rig beside it.

For component-style authoring, a mode config can be a data-only component in the
same group, with the rig reading exactly one and constructing the matching mode
object. The enforced group is what makes that safe.

## Sources

| Source | Use |
|---|---|
| `DesktopInputSource` | WASD, mouse look, space, shift, mouse-left grab |
| `XrInputSource` | `xr_left_stick_*` movement, `xr_right_stick_*` turn and look, controller buttons |
| `AutoInputSource` | XR controllers when the host reports tracking, desktop otherwise. Still one exclusive source |
| `RemoteInputSource` | Intent from a network peer, replay or AI. Write on the network thread; the rig runs the same local pipeline |
| `NullInputSource` | Servers, headless tests, cutscenes |

`RemoteInputSource` is the important distinction: a remote player is not an
inactive local controller. The rig still predicts, runs modes and updates pose
locally; only the intent comes from elsewhere.

## Modes

`WalkMotionMode` is the first one: planar movement relative to body yaw, look
turns the yaw, optional sprint multiplier. It emits `DesiredVelocity`; a
`KinematicBodyStep` integrates it. `PhysicsCharacterBodyStep` turns the same
command into a character-controller velocity and reads the physics result back.

### Spherical gravity (a player on a planet)

The whole stack is world-up by default: `WalkMotionMode` builds its basis in the
XZ plane, and both physics steps treat world Y as vertical. On a planet that is
wrong in three separate places — the heading is not tangent, a jump pushes along
+Y instead of away from the ground, and radial velocity reads as horizontal speed
and gets cancelled every tick.

`PlayerRigComponent.GravityAligned` swaps in the radial versions:

```xml
<Component type="PlayerRigComponent" PhysicsBody="True" Walk="True"
           GravityAligned="True" FallResetDistance="250" />
```

| Piece | What changes |
|---|---|
| `SphericalWalkMotionMode` | Up comes from the gravity field, the heading is carried and re-projected onto the tangent plane each tick, look turns around the local up, and `PlayerBody.Orientation` is published so the view rig tilts with the surface |
| `GravityAlignedBodyStep` | Jump is an impulse along up, and the velocity it shapes is the tangent component, so the radial component the backend integrated survives |
| `FallResetHeight` | Ignored in this mode: the far side of a planet is legitimately below any Y floor. Use `FallResetDistance` (distance from spawn, `0` disables) |
| `FallReset` | Master switch for the out-of-bounds reset, in both modes. `FallReset="False"` keeps the rig wherever physics puts it; the thresholds stay authored, so turning it back on needs no retune |

`GravityUp` (V12.Basic) is the shared helper: it sums the backend's uniform
gravity and its point-mass field exactly as the integrator does, so the mode and
the step agree with what actually pulls the body. Zero gravity reports world up,
so a scene without a field still works.

The field itself comes from `GravitySourceComponent` — see
[`BUILDING_GAMES.md#space-and-point-gravity`](BUILDING_GAMES.md#space-and-point-gravity).
A point-gravity scene must also zero the backend's uniform gravity, or the two
add together.

Notes:

- A physics body is required. `GravityAligned` picks a radial *body step*; a
  kinematic rig with no physics body keeps `KinematicBodyStep`, which is planar
  and does not apply gravity at all.
- The desktop view rig uses `PlayerBody.Orientation`, so the camera horizon
  follows the surface. XR keeps yaw-only on purpose: the origin copies that
  rotation every frame, so roll would turn the whole world sideways.
- Choosing a mode or step in code still wins; `GravityAligned` only fills in the
  defaults.
- Reading `GravityUp` directly is enough for bespoke behaviour (a water mode, a
  jetpack) that does not want the whole walk stack.

See [`PLAYER_PHYSICS_AND_PREDICTION.md`](PLAYER_PHYSICS_AND_PREDICTION.md) for the
body steps, Boneworks-style constraints, and the prediction overlay.

Additive behaviour such as gravity providers, pose IK and grab should read the
intent and body but never write the body. That is what keeps one writer.

Equipped tools and the shared laser live in [`TOOLS.md`](TOOLS.md); a tool reads
the laser hit, never the body.

## Migration status

| Sample | State |
|---|---|
| `HelloXR` | Migrated. `PlayerRigComponent` with XR input and walk; the controller handles grab and reset only |
| `AvatarXR` | Migrated. Rig moves the player; the avatar rides along and IK follows the head/hands |
| `ControllerDemo` | Not migrated. It is a raw gamepad/input demo on purpose |
| `PhysicsPlayground` | Migrated to the player tree: one `Player` element with the dynamic capsule, the rig and the view rig, camera/XR origin as children (`ChildrenFollow="True"`), and platform carry feeding `ExternalVelocity` |
| `ToolTest` | Desktop tool demo on the tree: laser, `world-editor` tool, mode keys, and three raycast buttons that prove the aim port |
| `VehicleDemo` | Migrated. Dynamic capsule on the rig; `SeatComponent` anchors it to cars built by `V12.Vehicle`, and `F` enters or leaves the driver seat |
| `MultiplayerDemo` | Not migrated. It needs the prediction overlay that reconciles from host state |
| `SpaceFlight`, `VoxelPlanet` | Not migrated. They need fly modes |
| `SkinnedCharacter`, `UiShowcase`, `HelloDotnet` | No local player; nothing to migrate |

## The player tree

A player is one authored element tree. The element that carries the physics body
also carries the rig, and everything presentational hangs off it:

```xml
<Element name="Player">
  <LocalTransform>
    <Position>0,0.9,8</Position>
  </LocalTransform>
  <Component type="RigidBodyComponent" Mass="1" CanSleep="False" />
  <Component type="ColliderComponent" Shape="Capsule" Width="0.7" Height="1.8" Depth="0.7" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" LockRotation="True"
             GroundProbeDistance="1" />
  <Component type="PlayerRigComponent" PhysicsBody="True" AutoInput="True" Walk="True" />
  <Component type="PlayerViewRigComponent" ChildrenFollow="True"
             EyeHeight="1.6" FloorOffset="0.9" />

  <Element name="DesktopCamera">
    <Component type="CameraComponent" Projection="Perspective" Fov="70"
               NearClip="0.05" FarClip="160" IsCurrent="True" />
  </Element>
  <Element name="XRRig">
    <Component type="XRRootComponent" />
    <!-- Head and hands -->
  </Element>
</Element>
```

`ChildrenFollow="True"` is the difference from the older layout: the view rig
places the camera at `EyeHeight - FloorOffset` above the capsule centre and the
XR origin at `-FloorOffset`, instead of moving a separate floor element. The
sibling layout (floor element plus separate `PlayerBody`) still works with the
flag off, and is marked `// TODO: remove this` in the source.

Why the tree rather than two siblings:

- one element to spawn, despawn, replicate or mark `NonPersistentComponent`;
- one root for a floating-origin rebase, with the children following for free;
- no name-based body lookup: the rig and the body are on the same element;
- the camera inherits the body's orientation, which is what makes a level horizon
  on a round planet work.

### The body can be nested

The rig no longer has to sit at the world root. A player under a planet group, a
room, or a moving platform is created and simulated in world space, and the
element keeps its parent-local pose (`ElementSpace` converts, in both directions,
for creation, the dynamic and character sync, kinematic movers and the socket
path). Spawn seeding, `Teleport` and `ResetToSpawn` take and store world poses.

The one unsupported parent is one whose world matrix has shear or a mirror, since
no local pose can reproduce it; the rig logs that once at attach. Keep player
parents to translate, rotate and uniform scale.

### Who writes the pose

- Position: the physics system, converted world to parent-local on write-back.
- Rotation: the rig. Every tick it publishes the view orientation to the body
  element: yaw for a planar walk, the full surface basis for `GravityAligned`, or
  the carrier rotation when seated. Children (camera, XR origin, capsule visual)
  inherit it. The physics system does not overwrite it for a rig-driven element,
  so capsule contact rotation can never roll the view.
- An unlocked dynamic body also receives the surface orientation on the backend,
  so its capsule matches the ground. A locked body keeps contacts out of the
  view entirely.

### Aiming

Gameplay asks the player where it is pointing, not a camera by name:

```csharp
if (viewRig.TryGetAimRay(out var origin, out var direction, out var source)) { }
```

or, from any element in the tree:

```csharp
var aim = ToolAim.PlayerAim(playerElement, xr: viewRig?.IsXr == true);
```

Desktop resolves the camera child, XR the tracked right hand, and the player's
own forward if neither exists (headless, a test). The search is scoped to the
player subtree first, so a spectator camera elsewhere in the scene cannot steal
the ray. `PickupSystem` and `ButtonSystem` use this, which is what lets the
laser, grabber, tools and buttons share one ray instead of the old
`PlayerComponent.GetAimRay()` special case.

### Multiplayer

Keep the local player tree out of replication. One `NonPersistentComponent` on
the player root marks the whole subtree transient, because
`NonPersistentComponent.IsTransient` walks ancestors. Remote peers see a separate
replicated avatar that mirrors the rig pose (the `HelloMultiplayer` pattern);
never nest the camera under a replicated avatar.

The body's `LocalTransform` should place the capsule centre at half its height.
The full annotated version, including spawn poses and the rigid-body settings, is
the quick start at the top of this page.

- The rig owns yaw and `ViewPitch`; the view rig applies them to the camera and
  the floor origin. A camera is never a second look authority.
- In XR the view rig sets `rig.SetMovementYaw(headYaw)`, so stick movement follows
  where the headset is looking even when the rig itself has not turned. Desktop
  clears it and falls back to the body yaw.
- The view rig re-follows the body from `GameRoot.OnFixedUpdate`, i.e. after the
  physics step and element sync, so the XR origin and every hand under it match the
  pose that was just simulated instead of trailing it by a frame.
- `rig.AddTrackedOffset(delta)` queues room-scale head travel. The next tick folds
  it into `PlayerCommand.PositionOffset`, so the body step still writes the pose.
- `rig.ExternalVelocity` is the surface velocity under the player (platform,
  vehicle). The walk mode shapes relative to it, so riding does not compound.
- `rig.ResetToSpawn()` restores the spawn pose and raises `ResetRequested`; the
  view rig binds the reset keys.
- Right-click captures the pointer on press; Escape (host) releases it, and a
  focus loss releases it too. The view rig never toggles capture, so repeated
  clicks cannot unlock it, and the grabber ignores desktop grabs while the
  pointer is free.
- `AutoInputSource` picks XR when the host reports `XRTrackingService`, desktop
  otherwise, and never samples both in one tick.

## Seats and carriers

`SeatComponent` is the shared attachment point for vehicles, benches and boats.
It lives on a child element of the carrier and exposes a world pose; it does not
move the player by hand.

```csharp
var seat = seatElement.AddComponent(new SeatComponent { RiderHeight = 0.45f });
if (seat.TryEnter(rig))
    // seated; rig.MotionMode is SeatMotionMode
seat.Exit(); // places the body beside the seat and restores the old mode
```

While seated:

- `PhysicsBodyComponent.SuspendSimulation()` releases the rig's backend body, so
  a housed capsule cannot push its carrier through a contact;
- `SeatMotionMode` sends the seat pose as an absolute `PlayerCommand`;
- the kinematic body step is the only writer of the element, as usual;
- `PlayerBody.HasOrientation` carries the carrier's pitch and roll, so the
  desktop camera and XR origin tilt with the vehicle;
- look input turns the rider's head within `ViewYawLimit`, not the carrier.

`V12.Vehicle` adds the driver seat automatically and gates an empty car on it.
`V12-Basic` itself has no vehicle dependency, so a chair that cannot move uses
the same component.

## Rules

1. One `PlayerRigComponent` per local player. Remote players use a remote source,
   not a second local rig.
2. One source, one motion mode and one body step at a time. Swapping is an
   explicit transition.
3. Only the body step writes `PlayerBody.Position`. Modes write a
   `PlayerCommand`; features read the body.
4. The rig is the only component that writes the owner transform, except for a
   physics step: the physics system syncs a simulated body's element from its
   post-step pose. Never add a second mover to compensate.

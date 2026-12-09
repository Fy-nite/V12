# Player physics and prediction

How the player rig composes movement, physics and client prediction. The short
version: prediction is an overlay, physics is a body step, and a motion mode
only produces a command.

> Scope: this is separate player-physics/prediction work. Its planned rows are
> not part of the interaction, tools or launcher stack.

## Three independent axes

| Axis | Decides | Examples |
|---|---|---|
| Motion mode | What movement means | walk, fly, swim, climb, seated, vehicle |
| Body step | How the command becomes a transform | kinematic, physics character controller, custom |
| Authority | Who decides and whether it is speculative | local, predicted, remote |

They compose. "Predicted physics walking" is a walk mode plus a physics body step
plus a prediction overlay. None of those is a mode of the others.

```
intent -> mode command -> body step -> PlayerBody -> pose / element
              ^                ^
              |                |
        prediction: snapshot before, replay after an authoritative correction
```

## Command phase

A mode does not write a position. It fills a `PlayerCommand`:

```csharp
public struct PlayerCommand
{
    public Vector3 DesiredVelocity; // walking / flying
    public Vector3 Force;           // continuous physics force
    public Vector3 Impulse;         // instantaneous physics impulse
    public Vector3 PositionOffset;  // room-scale travel, teleport, scripted step
    public bool Jump;
}
```

`WalkMotionMode` fills `DesiredVelocity` and shapes it with ground and air
acceleration, friction and jump. A future `FlyMode` can fill either. A physics
mode can add `Force` and let the controller resolve collision.

## Body steps

| Step | Behaviour |
|---|---|
| `KinematicBodyStep` | Integrates desired velocity directly. Planar, gravity-free, the default |
| `PhysicsCharacterBodyStep` | `Read` pulls position, velocity and grounded state before the mode; `Apply` writes desired horizontal velocity, preserves vertical velocity unless jumping, applies forces and impulses. Collision and gravity belong to the controller |
| `PhysicsDynamicBodyStep` | Accelerates a dynamic rigid body toward the desired velocity with a capped impulse, jumps with an upward impulse, and leaves contacts and gravity to the backend |
| Custom `IPlayerBodyStep` | Any other backend: a vehicle seat, a replaying body, a scripted platform |

A physics step wraps an `IPhysicsBody`. The minimum desktop physics body is:

```xml
<Element name="PlayerBody">
  <LocalTransform>
    <Position>0,0.9,2</Position>
  </LocalTransform>
  <Component type="ColliderComponent" Shape="Capsule" Width="0.7" Height="1.8"
             Depth="0.7" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic"
             LockRotation="True" GroundProbeDistance="1" />
  <Component type="PlayerRigComponent" PhysicsBody="True" AutoInput="True"
             Walk="True" MoveSpeed="4.2" JumpSpeed="5.2" />
</Element>
```

The camera and view side live on a separate floor element; the complete recipe is
[`PLAYER_RIG.md`](PLAYER_RIG.md#quick-start-a-working-player).
`PhysicsBodyComponent` must be on the same element as the rig. The rig resolves
it lazily, so component order in WorldML does not matter, and it picks the step
from the body kind: a character controller takes velocity, a dynamic body takes
the impulse step.

### Character controller or dynamic body

- **Character controller** (`PhysicsBodyType.Character`): the backend runs
  collide-and-slide from the velocity you write. Snappy, cheap, no pushing props.
- **Dynamic capsule** (`PhysicsBodyType.Dynamic`): the player is a real rigid
  body. Pushes, grabs and moving platforms act on it, which is what a
  Boneworks-style scene needs. Walking accelerates through impulses so contacts
  are not cancelled every tick.

A dynamic body only reports `IsOnFloor` when a ground probe is configured, because
the backend does not probe dynamic bodies by default:

```xml
<Component type="PhysicsBodyComponent" BodyType="Dynamic" LockRotation="True"
           GroundProbeDistance="1.0" />
```

Roughly half the capsule height plus 0.1m of slack. Without it `Grounded` stays
false and the pawn cannot jump.

### Transform ownership

Physics elements are synced by `PhysicsLocomotionSystem`, which writes the
element pose from the body pose right after the physics step. The rig therefore
does **not** write the transform for a physics step; `IPlayerBodyStep.WritesBodyTransform`
is false there and true for `KinematicBodyStep`. One writer per body kind, and no
stale pose overwriting the step result.

### Carriers

`PlayerRigComponent.ExternalVelocity` is the velocity of the surface the player
stands on, not an extra push:

```csharp
rig.ExternalVelocity = platform.Velocity; // before the rig ticks
```

The rig copies it to `PlayerBody.CarrierVelocity` and the walk mode shapes input
and friction against `body.Velocity - CarrierVelocity`, then adds the carrier
back. Standing still on a mover therefore holds the platform speed instead of
compounding it, and walking on it adds the player's own speed on top. Use it for
moving platforms and vehicle decks.

### Room-scale travel

`PlayerRigComponent.AddTrackedOffset(delta)` queues physical headset movement for
the next tick; the rig folds it into `PlayerCommand.PositionOffset`, which every
step applies as a position change. The view rig computes the delta from the
tracked head and rotates it by the rig yaw, so it stays one body writer.

## Prediction overlay

Prediction wraps the rig rather than replacing a mode:

```csharp
var predicted = new PredictedPlayer(rig, authority);
predicted.Tick(deltaTime, localSource);
predicted.Reconcile(snapshot);
```

It should:

1. Capture a snapshot before the tick: body, mode state, and every body the local
   player owns.
2. Run the rig with local intent.
3. Store `(sequence, intent, snapshotAfter)` in a ring buffer.
4. On an authoritative snapshot for sequence `N`, restore the snapshot at `N`,
   replay intents `N+1..now`, and adopt the result.
5. Smooth small visual differences, snap large ones.

`MultiplayerPlayerController` already does steps 1 to 4 for a position and a
hand-written `ComputeStep`. The rig generalises it so a physics body step and a
pose feature can participate.

`RemoteInputSource` is the server side of the same pipeline: the authority feeds
intent, runs the same rig, and publishes snapshots. It is a data source, not an
inactive controller.

## Boneworks-style physics

This is where "predict everything" fails, so scope it deliberately.

- The player body is a character controller or rigid body, not a teleporting
  capsule. Hands and held props are physical bodies joined by constraints.
  Locomotion applies forces, which is why grabbing a wall can stop you.
- Predict the **movement proxy**: the capsule/controller, input state, jump and
  coyote timers, and the constraints the player owns. Those are small and
  replayable.
- Do **not** rewind the entire physics world. Contact ordering, broadphase, and
  floating point make full-world replay diverge, and it is expensive. Predict the
  bodies you own.
- Held props are the hard case. If the hand is predicted and the prop is
  host-authoritative, the constraint spans two authorities. Pick one of:
  - one side owns the pair while held, or
  - predict the held body locally and accept soft correction, releasing and
    re-grabbing if the correction exceeds a threshold.
  `EntityAuthorityStore` and `SimulatingUser` are the ownership primitives for
  that decision.
- Full-body physics can stay presentational: the authoritative capsule drives
  the position, and the local ragdoll follows it with constraints and smoothing.
  Most Boneworks-like games avoid making the network solve a ragdoll.

## Determinism

For replay to work, the body and mode must be deterministic:

- fixed timestep, same update order
- no wall-clock time, no unseeded random
- the same physics backend on both sides
- snapshot/restore for every body the local player influences

`PhysicsService.Step` runs at a fixed timestep, and `IPhysicsBody` exposes
position, rotation, velocity, forces and character-controller flags. There is no
whole-world snapshot yet; capture the bodies you own instead.

## Implemented and planned

| Piece | State |
|---|---|
| `PlayerCommand`, `IPlayerBodyStep`, `KinematicBodyStep`, `PhysicsCharacterBodyStep` | Implemented |
| `PhysicsDynamicBodyStep` and the dynamic ground probe | Implemented |
| `WalkMotionMode` emitting a command | Implemented |
| Physics body step for an owner with `PhysicsBodyComponent` | Implemented |
| `PredictedPlayer` overlay and snapshot capture | Planned |
| Held-body authority and correction threshold | Planned |
| `PhysicsPlayground` on the rig | Migrated |
| `MultiplayerDemo` prediction on the overlay | Planned |

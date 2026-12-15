# Terrain LOD focus anchors

A voxel planet streams detail around **one viewpoint** by default: the current
camera, or the XR head / local player when no camera is current. That is enough
for a walking player and for a camera that rides a vehicle.

It is not enough when something that needs ground is somewhere else:

- a free-fly or spectator camera watching a car,
- another player's vehicle,
- an AI car, a rolling prop, or a physics object that travels on its own,
- a vehicle the local player is not sitting in.

Those objects sit on coarse LOD chunks. Only level-0 chunks get collision, so a
car in a coarse ring has **no collider** and can drive straight through the
surface. Frame drops make it worse, because streaming dispatches on fixed ticks.

A **focus anchor** is a world position the planet treats as a second (or third,
or Nth) viewpoint. It keeps a tight level-0 ring around that position, streams
those chunks first, and gives them static colliders.

## Who needs to do what

| Situation | What to do |
|---|---|
| Player walking on the planet | Nothing. The camera (or XR head / player) is the viewpoint. |
| Driving a car with the camera on it | Nothing. |
| Any vehicle anywhere in the world | Nothing. `VehicleComponent` implements the anchor. |
| An AI car, rolling prop or remote player | Attach `VoxelFocusAnchorComponent` to the element. |
| A custom package that already knows its position | Implement `ILodFocusAnchor` on that component. |
| Two fixed positions, no elements (cutscene, server) | Set `AutoViewpoint="False"` and call `VoxelPlanetComponent.SetViewpoint` for one; add a tiny anchor component for more. |

Anchors are opt-in on purpose. Making every rigidbody an anchor would stream
full detail around every crate, fragment and piece of debris.

## Quick start

### A vehicle (automatic)

`V12.Vehicle.VehicleComponent` is an `ILodFocusAnchor`. A car built with
`VehicleBuilder` or authored in WorldML needs no extra component:

```xml
<Element name="Car">
  <Component type="RigidBodyComponent" Mass="1350" CanSleep="False" />
  <Component type="ColliderComponent" Shape="Box" Width="1.9" Height="1.2" Depth="4.4" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" GravityScale="1" />
  <Component type="VehicleComponent" TirePreset="street" TransmissionPreset="street5" />
</Element>
```

The optional `LodFocusRadius` on the car overrides the radius in metres. Zero
(the default) uses the planet's `AnchorDetailDistance`.

```xml
<Component type="VehicleComponent" LodFocusRadius="40" />
```

### Anything else (one component, no code)

`V12.Voxel.Components.VoxelFocusAnchorComponent` is the authoring form of the
contract. Put it on the element that should keep the ground around it:

```xml
<Element name="AICar">
  <Component type="RigidBodyComponent" Mass="900" CanSleep="False" />
  <Component type="ColliderComponent" Shape="Box" Width="1.8" Height="1.2" Depth="4" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" GravityScale="1" />
  <Component type="VoxelFocusAnchorComponent" Radius="32" Enabled="True" />
</Element>
```

| Property | Default | Meaning |
|---|---|---|
| `Radius` | `0` | Level-0 radius in metres; `0` uses the planet default (two chunks) |
| `Enabled` | `true` | Turn the anchor off without removing the component |

The anchor follows the element's world transform, so it moves with the body on
every selection pass.

### Code (`ILodFocusAnchor`)

The engine contract is in `V12.Core.Core.Interfaces`:

```csharp
public interface ILodFocusAnchor : IComponent
{
    bool IsLodFocusActive { get; }
    Vector3 LodFocusPosition { get; }  // world metres
    float LodFocusRadius { get; }      // metres; 0 = planet default
}
```

Implement it on a component that already owns the position:

```csharp
using System.Numerics;
using V12.Components;
using V12.Core.Core.Interfaces;

public sealed class DroneFocus : ComponentBase, ILodFocusAnchor
{
    public bool IsLodFocusActive => Owner is { Active: true };

    public Vector3 LodFocusPosition => Owner is { } owner
        ? owner.WorldTransform.Translation
        : Vector3.Zero;

    public float LodFocusRadius => 24f;
}
```

Rules:

- The component must be on the element. The planet scans its own world.
- Return `false` from `IsLodFocusActive` while the element is inert or its body
  has not spawned. The planet then skips it without removing it.
- `LodFocusPosition` is world space. The planet converts it to planet-local.
- `LodFocusRadius` is the level-0 ring the anchor asks for. The planet clamps it
  to at least one chunk.

## How the planet uses an anchor

1. **Scan.** `VoxelPlanetComponent` walks its own world every
   `AnchorScanInterval` (0.25 s by default) and collects `ILodFocusAnchor`
   components. The planet's own chunk elements are skipped. If there are more
   anchors than `MaxFocusAnchors`, the ones nearest the viewpoint win.
2. **Select.** Anchors are passed to `VoxelLodSelection` as extra
   `VoxelLodFocus` points. The traversal is still one octree: a focus cannot
   stack a level-0 chunk on a coarse parent the main view selected, so there is
   no overlapping terrain.
3. **Stream.** The create queue is ordered by distance to the nearest focus, so
   the ground under a car streams before the far coarse shell.
4. **Collide.** `VoxelColliderComponent` builds static bodies around every
   anchor, not just the viewpoint.

Anchors do not replace the main viewpoint: it still decides the view distance
and the outer LOD rings. Anchors add detail points on top of it.

## Collision

`VoxelColliderComponent` computes one collision focus per anchor:

- the ring is the anchor's detail radius minus one chunk, so a body never sits on
  a chunk that carries a skirt;
- it is kept to at least one chunk before the `CollisionRadius` cap, so a
  deliberately tight anchor still gets the chunk under it;
- the main viewpoint keeps its own focus, so a vehicle and the player can both
  have ground at the same time.

Only level-0 chunks collide. An anchor with a huge radius still needs its L0
chunks loaded; `MaxLoadedChunks` remains the hard cap.

## Tuning

Planet (`VoxelPlanetComponent`):

| Property | Default | Meaning |
|---|---|---|
| `AutoFocusAnchors` | `true` | Discover and follow anchors |
| `AnchorDetailDistance` | `0` | Default radius in metres; `0` = two chunk sizes |
| `MaxFocusAnchors` | `8` | Cap per planet, nearest to the viewer wins |
| `AnchorScanInterval` | `0.25 s` | Seconds between anchor rescans |

Methods and diagnostics:

| Member | Meaning |
|---|---|
| `RefreshFocusAnchors()` | Rescan on the next fixed step (after a runtime spawn) |
| `GetFocusAnchors(list)` | Copy the active anchors in planet-local metres |
| `FocusAnchorCount` | Anchors currently followed |

Collider (`VoxelColliderComponent`):

| Property | Default | Meaning |
|---|---|---|
| `CollisionRadius` | `40` | Upper bound for every focus, including anchors |
| `BodiesPerTick` | `3` | Shared body-build budget (nearest focus first) |
| `AutoFocus` | `true` | Follow the planet's viewpoint; anchors are always included |

Vehicle (`VehicleComponent`): `LodFocusRadius` in metres, `0` = planet default.

**Cost.** A ring costs roughly `3*pi*(radius/chunkSize)^2` chunks. The default
anchor radius of two chunks is a few dozen chunks at most, and an anchor near the
camera shares most of them with the main view. Eight anchors at the default
radius stay well under a typical `MaxLoadedChunks`. Raise the radius for a fast
vehicle; lower `MaxFocusAnchors` if a scene has many cars and the budget matters.

## Multiplayer

- Anchors are **local presentation**. They are not replicated and add no network
  traffic. Each peer resolves the cars and props it renders.
- `VehicleComponent` works on replica peers too: `LodFocusPosition` uses the
  chassis body when this peer simulates it, and the replicated element transform
  otherwise.
- Anchors are scanned in the planet's own world only, so a car in another loaded
  world does not add chunks to this planet.
- The nearest-first anchor cap means a crowded scene degrades gracefully.

## Debugging

- The planet inspector shows **Focus Anchors**, plus the usual `Chunks`,
  `Selected`, `Pending Stream` and `In Flight` counters.
- The collider inspector shows **Focus Points** (the main viewpoint plus anchors).
- `FocusAnchorCount == 0` usually means one of: `AutoFocusAnchors` is off, the
  element is inactive, `Enabled` is false, or the element is in another world.
- Chunks around a car but no bodies usually means `CollisionRadius` is smaller
  than the anchor's ring, or the planet is scaled (collision logs a warning and
  skips scaled planets).
- Coarse chunks under a car usually means the anchor radius is smaller than one
  chunk, `MaxFocusAnchors` is saturated by nearer cars, or `MaxLoadedChunks` is
  stopping subdivision.

## Covered by

- `V12.Voxel.Tests.CheckLodSelectionFollowsFocus`: an extra focus gets a level-0
  ring, the main view keeps its detail, leaves stay disjoint and bounded.
- `VoxelCollisionTests.Planet_KeepsDetailAndColliders_UnderAFocusAnchor`: a body
  over an anchor stands on a planet whose camera is 150 m away.
- `VoxelCollisionTests.FocusAnchorComponent_IsAuthorableInWorldML`: the no-code
  component parses from a scene with its `Radius` and `Enabled` attributes.
- `VehicleTests.Vehicle_IsALodFocusAnchorOnItsChassis`.

See also [`VOXEL.md`](VOXEL.md) for LOD and streaming, and
[`VEHICLE.md`](VEHICLE.md) for the vehicle itself.

# V12.Voxel.Physics

Static collision for `V12.Voxel` planets.

`V12.Voxel` deliberately has no physics reference: it can simulate a planet on a
headless server with no backend at all. This package is the optional bridge. It
attaches to the same element as a `VoxelPlanetComponent`, watches the chunks that
stream in, and gives the level-0 chunks near the viewpoint a static
`MeshShape.Custom` body built from their triangle soup.

That is the whole trick: a character controller only needs collision where the
player can touch the ground, so it does not matter that the far LOD is
non-collidable. A 40 m collision radius usually costs a few dozen bodies, and a
brush rebuild swaps only the chunks it actually touched.

## Install

```xml
<PackageReference Include="Finite.V12.Voxel.Physics" Version="1.0.0" />
```

The gamepak must pin the assembly before WorldML parses, exactly like
`V12.Voxel` itself:

```csharp
static MyGamepak()
{
    System.Reflection.Assembly.Load("V12.Voxel");
    System.Reflection.Assembly.Load("V12.Voxel.Physics");
    _ = typeof(V12.Voxel.Physics.VoxelColliderComponent);
}
```

## Use

```xml
<Element name="Planet">
  <Component type="VoxelPlanetComponent" Radius="28" VoxelSize="1" ChunkCells="8" />
  <Component type="VoxelColliderComponent" CollisionRadius="40" />
  <Component type="GravitySourceComponent" SurfaceRadius="28" SurfaceGravity="9.81" />
</Element>
```

`VoxelColliderComponent` options:

| Property | Default | Meaning |
|---|---|---|
| `CollisionRadius` | 40 m | Planet-local radius of chunks kept collidable |
| `BodiesPerTick` | 3 | Body builds allowed per component tick |
| `AutoFocus` | true | Follow the planet's LOD viewpoint |
| `Focus` | origin | Planet-local override when `AutoFocus` is false |

Read-only: `BodyCount`, `PendingBodyCount`.

Collision follows the planet's **focus anchors** as well as the camera. A vehicle
implements the engine `ILodFocusAnchor` contract, and any element can carry the
`VoxelFocusAnchorComponent` from `V12.Voxel`, so `VoxelColliderComponent` builds
the same static bodies around every car or prop, even when the camera is a
spectator. Each anchor's ring is clamped to its own detail radius and to
`CollisionRadius`, and stays one chunk inside the ring so a body never sits on a
skirt. Full guide: [`Docs/LOD_FOCUS_ANCHORS.md`](../Docs/LOD_FOCUS_ANCHORS.md).

## Requirements and limits

- The planet element must be uniformly scaled. A scaled planet logs a warning
  and skips collision because the chunk meshes are authored in unscaled
  planet-local metres.
- Only level-0 chunks collide. `CollisionRadius` should stay inside
  `DetailDistance`, or the player can reach a coarser ring with no collider.
- Bodies are static. Moving or rotating the planet element re-poses them; a
  planet that changes shape of the whole element every tick is better served by
  a kinematic body and a game-side adapter.
- A remeshed chunk destroys and rebuilds its body. `V12.Physics` has no in-place
  mesh-shape swap yet, and a body rebuild for one chunk is cheaper than keeping a
  stale collider.
- Triangle collision is one-sided in Bepu. `V12.Physics` converts the engine's
  counter-clockwise mesh winding to the backend's convention, so the collision
  surface is the side the renderer draws. A backend that expects the other
  convention needs the same conversion.

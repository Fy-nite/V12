# V12.Voxel

Deformable signed-distance voxel planets for V12.

`V12.Voxel` turns one element into a planet: an analytic sphere pushed around by
seeded value noise, streamed as distance-lodded chunks, meshed with surface nets,
and editable with spherical brushes. Only edited voxels cost memory, and only the
chunks a brush touched are remeshed.

The working set follows the viewer, not the planet: the finest ring keeps one
voxel per metre around the camera, each ring outward doubles the sample spacing,
and the coarsest ring always covers the whole silhouette. A 500 m planet keeps a
few hundred chunks loaded instead of 44,000.

This is the same package used by `V12-Samples/VoxelPlanet`, where the planet is
walked on, carved with Dig / Fill / Smooth and given physics collision.

Design notes, performance measurements and renderer-slot development details
live in [`Docs/VOXEL.md`](../Docs/VOXEL.md).

## Install

Reference the package from a game project:

```xml
<PackageReference Include="Finite.V12.Voxel" Version="1.0.0" />
```

Collision is a separate optional package:

```xml
<PackageReference Include="Finite.V12.Voxel.Physics" Version="1.0.0" />
```

`V12.Voxel` is an optional engine module, not part of the renderer. After a
restore, run `tools/sync-v12.ps1` so every renderer slot carries
`V12.Voxel.dll`, or add this to the game project to put the assembly inside the
pak:

```xml
<ItemGroup>
  <V12PakExtension Include="V12.Voxel" />
  <V12PakExtension Include="V12.Voxel.Physics" />
</ItemGroup>
```

WorldML resolves component types by scanning assemblies that are already
loaded, and a referenced package loads lazily. If a world uses a voxel planet,
pin the package in the gamepak's static constructor before world parsing:

```csharp
static MyGamepak()
{
    System.Reflection.Assembly.Load("V12.Voxel");
    System.Reflection.Assembly.Load("V12.Voxel.Physics"); // if you use collision
    _ = typeof(V12.Voxel.Components.VoxelPlanetComponent);
    _ = typeof(V12.Voxel.Physics.VoxelColliderComponent);
}
```

The `VoxelPlanet` sample does exactly this; see
`V12-Samples/VoxelPlanet/Scripts/VoxelPlanetGamepack.cs`.

## Quick start (WorldML)

```xml
<Element name="Planet">
  <Component type="TransformComponent" x="0" y="0" z="0" />
  <Component type="VoxelPlanetComponent"
             Radius="500" VoxelSize="1" ChunkCells="16"
             Seed="1207" NoiseAmplitude="12" NoiseFrequency="0.03"
             NoiseOctaves="3" CrustThickness="8"
             DetailDistance="64" ViewDistance="600" />
  <Component type="VoxelColliderComponent" CollisionRadius="48" />
  <Component type="GravitySourceComponent" Mu="2452500" SurfaceRadius="500" />
</Element>
```

The component builds on the first fixed step after attach, not on the frame it
is parsed. `Terrain` is null and `IsBuilt` is false until then. Give the
element a position and, if you want the planet to orbit or rotate, move or
rotate that element: all voxel data is planet-local.

## `VoxelPlanetComponent`

The authoring component. It creates chunk child elements on demand, each with a
`VoxelChunkMesh` and a sibling `MaterialComponent` (roughness 0.96), streams them
in and out around a viewpoint, and pumps the remesh queue from
`GameRoot.OnFixedUpdate`.

| Property | Default | Meaning |
|---|---|---|
| `Radius` | 28 m | nominal surface radius in planet-local metres |
| `VoxelSize` | 1 m | density sample spacing at LOD level 0 |
| `ChunkCells` | 8 | cells per chunk edge; level-0 chunk is `VoxelSize * ChunkCells` |
| `Seed` | 1207 | deterministic base-terrain seed |
| `NoiseAmplitude` | 2.9 m | peak radial displacement of the base surface |
| `NoiseFrequency` | 0.075 | base noise cycles per metre |
| `NoiseOctaves` | 2 | value-noise octaves (1..5) |
| `CrustThickness` | 4 m | thickness of the surface band the selector tracks |
| `DetailDistance` | 96 m | radius kept at the finest voxel size |
| `ViewDistance` | 4000 m | distance at which refinement stops |
| `LodHysteresis` | 1.25 | extra travel before an LOD ring flips |
| `MaxLoadedChunks` | 6000 | hard cap on loaded chunk elements |
| `ChunksPerTick` | 8 | chunk creates per fixed tick |
| `SelectionInterval` | 0.15 s | seconds between LOD selection passes |
| `AutoViewpoint` | true | follow the world's current camera, or the local player when no camera is current (XR) |
| `Focus` | origin | planet-local viewpoint when `AutoViewpoint` is off |
| `AutoFocusAnchors` | true | also keep detail around every `ILodFocusAnchor` in the world (vehicles) |
| `AnchorDetailDistance` | 0 | metres of detail around an anchor that sets no radius; 0 = two chunks |
| `MaxFocusAnchors` | 8 | upper bound on anchors followed at once |
| `AnchorScanInterval` | 0.25 s | seconds between rescans for anchors |
| `Skirts` | true | hang aprons where a chunk borders a coarser ring |
| `SectorMerging` | true | merge chunks into one mesh per sector before drawing |
| `SectorChunks` | 4 | chunks per sector edge; up to 64 chunks per draw item |
| `SectorsPerTick` | 4 | sector merges dispatched per fixed tick |
| `ThreadedMeshing` | true | build chunk and sector meshes on the thread pool |
| `MesherThreads` | 0 | worker threads; 0 picks logical cores minus one |

Read-only state:

| Member | Meaning |
|---|---|
| `Terrain` | live `VoxelTerrain`, null until the first build |
| `IsBuilt` | true after the startup build succeeds |
| `ChunkCount` | number of loaded chunk meshes |
| `SectorCount` | merged draw items |
| `ChunksInFlight` | chunk mesh jobs still running or queued |
| `LastSectorMilliseconds` | wall time of the most recent sector merge batch |
| `SelectedChunkCount` | chunks the LOD selection wants loaded |
| `PendingChunkCount` | chunks queued to stream in or out |
| `EditedVoxelCount` | number of voxel samples a brush has written |
| `PendingRemeshCount` | chunks waiting for a budgeted remesh |
| `LastRemeshMilliseconds` | wall time of the most recent remesh batch |
| `LastStreamMilliseconds` | wall time of the most recent streaming batch |
| `Viewpoint` / `HasViewpoint` | planet-local point LOD and collision follow |
| `FocusAnchorCount` | vehicles/anchors currently followed |
| `GetFocusAnchors(list)` | copies active anchors in planet-local metres |
| `RefreshFocusAnchors()` | rescan anchors on the next fixed step |
| `TryGetChunk(key, out mesh)` | looks up a loaded chunk mesh |
| `GetLoadedChunkKeys()` | snapshot of loaded chunk keys for late adapters |

Events:

| Event | Meaning |
|---|---|
| `BrushApplied(VoxelBrushResult)` | a brush changed the field; chunks are dirty |
| `ChunkLoaded(key, mesh)` | a chunk element exists and its mesh is built |
| `ChunkRebuilt(key, mesh)` | a chunk replaced its geometry in place |
| `ChunkUnloaded(key)` | a chunk element left the world |

Settings are read once, when the planet builds. Changing them after the first
fixed step does not rebuild the terrain. Set them before play or from the
inspector before the first tick.

The component currently uses `VoxelPalette.Default`. For a custom palette or a
different settings set, construct a `VoxelTerrain` directly (see below).

## Queries

All component query methods take **world** coordinates and return a world-space
`VoxelHit`:

```csharp
var planet = element.GetComponent<VoxelPlanetComponent>();
if (planet != null &&
    planet.TryRaycast(cameraPosition, cameraForward, out var hit))
{
    // hit.Point / hit.Normal / hit.Distance are world-space.
}
```

| Method | Meaning |
|---|---|
| `TryRaycast(origin, direction, out hit, maxDistance = 300)` | first surface along a world ray |
| `TryUseTool(origin, direction, radius, mode, strength, out hit)` | raycast and apply one brush at the hit; Dig nudges in, Fill nudges out |
| `ApplyWorldBrush(center, radius, strength, mode)` | brush at a world point, no raycast (explosions, scripted craters, replay) |
| `ApplyLocalBrush(VoxelBrush)` | brush in planet-local space; public for server-side simulation |
| `SetViewpoint(localPosition)` | drive LOD from a point instead of the camera |

`TryUseTool` is the held-tool path: the brush is nudged into the surface for
`Dig` and just outside it for `Fill`, so a held tool carves instead of shaving
the skin. Radius and strength are converted from world metres through the
element's uniform scale.

`BrushApplied` fires once per non-empty brush after the dirty chunks have been
queued. Use it for HUD counters, sound or decals.

For a headless server or a scripted scene, turn off camera following and drive
the view directly:

```csharp
planet.AutoViewpoint = false;
planet.SetViewpoint(new Vector3(planet.Radius, 0f, 0f));
```

## Brushes

```csharp
var result = planet.ApplyLocalBrush(
    VoxelBrush.Dig(centerLocal, radius: 2f, strength: 1f));
```

| Mode | Effect |
|---|---|
| `Dig` | adds density, turning solid into air |
| `Fill` | removes density, turning solid into ground |
| `Smooth` | blends each sample toward its six-neighbour average |

`VoxelBrush.Strength` is in metres of density: a strength equal to
`VoxelSize` moves the surface about one voxel at the brush centre in one
application. The falloff is smoothstep. `Smooth` reads its neighbours from the
pre-edit state and stages its writes, so it does not feed on itself.

`VoxelBrushResult` reports `ChangedVoxels` and the inclusive level-0 chunk region
that may need remeshing. `ForEachChunk` enumerates those keys. An empty result
means the brush did not change a single sample.

## Baked surfaces (imported planets)

The base surface does not have to be procedural. A planet can wear six cube-face
height maps - `face0.r32` .. `face5.r32`, 32-bit little-endian floats baked in
Blender axes (Z-up) - and behave exactly like a noise planet: chunking, LOD,
brushes, collision and raycast are unchanged.

```xml
<Component type="VoxelPlanetComponent"
           Radius="60" VoxelSize="1" ChunkCells="8"
           SurfaceMapPath="v12://Assets/planet_faces"
           SurfaceMatchRadius="True" />
```

`SurfaceMapPath` is either a folder (the six `face*.r32` are read from it) or a
pattern containing `{0}` (`.../face{0}.r32`). `SurfaceMatchRadius` rescales the
maps so their mean radius is `Radius`, which is usually what you want: a bake is
in the modelling tool's units, not metres. Without it, `SurfaceScale` is the
metres-per-map-unit factor, and the loaded range is logged at build time.

```text
[Voxel] Baked surface 'v12://Assets/planet_faces': 1024^2 per face,
        radius 52.8-65.0 m (mean 60.0, nominal radius now 60.0)
```

What happens underneath:

1. `PlanetSdf` loads the six faces through the game's `IAssetResolver`, checks
   they are equal, square float maps, and builds a mip chain.
2. `VoxelField.SampleBase` returns `|p| - surface(dir)` instead of
   `|p| - (Radius + noise)`. `IPlanetSurface` is the seam; `PlanetSdf` is one
   implementation.
3. `VoxelPlanetSettings.Surface` carries it, so `MaxRadius` and
   `MinCrustRadius` come from the maps' real texels. The crust band, the LOD
   root and the raycast's core skip therefore cover the sculpted planet, not the
   authored radius sphere.
4. LOD: a coarse chunk samples a mip level whose texels are about as wide as its
   lattice spacing, so distant rings read as a smoothed planet instead of
   aliasing a 1024^2 face into noise. 1024^2 x 6 costs about 24 MB plus a third
   for the mips, and loads in a couple of hundred milliseconds.

A map that fails to load logs once and leaves the procedural planet in place, so
a bad path costs the sculpt, not the ground. Brush edits still live on top: they
are per-voxel overrides and do not care where the base surface came from.

## How the planet is built

1. **Base field.** `VoxelField` evaluates a sphere of `Radius` displaced by
   fractal value noise (or a baked `IPlanetSurface`, see above). It returns a
   signed distance: negative is solid, positive is air, and the surface is the
   zero set. The noise is a small in-package implementation with no dependency
   or global state, so the same seed produces the same planet on every machine.
   At coarse LODs the octaves the lattice cannot resolve are faded out, so
   distant rings do not alias.
2. **LOD selection.** `VoxelLodSelection` walks an octree over the chunk grid.
   A node is subdivided while the viewpoint is inside
   `DetailDistance * 2^(level-1)` and left as a leaf otherwise. Level 0 is the
   base voxel lattice; level *L* samples every `2^L`-th voxel. The coarsest
   level covers the whole planet.
3. **Streaming.** The component diffs selection against the loaded set and
   streams under a per-tick budget, destroying far chunks and creating near ones.
   The initial fill is nearest-first too, so the ground under the viewer is
   meshed and collidable before the far coarse shell. Unloaded chunks release
   their density grid.
4. **Chunk meshing.** Each chunk caches an `(n + 2)^3` density grid with a
   one-cell border. `VoxelSurfaceNets` emits one vertex per active cell and one
   quad per sign-changing grid edge. Quads are owned by the chunk containing
   the edge's minimum cell and vertex positions come from global voxel
   coordinates, so neighbouring chunks at the same level are crack-free without
   a seam pass. Normals come from the cached gradient; colours come from the
   depth palette plus a little quantised grain. A chunk that borders a different
   LOD hangs a short skirt from its open edges. The game thread samples the grid
   and the surface-nets pass runs on the thread pool.
5. **Sector merging.** Chunks are grouped per LOD level and concatenated into one
   `VoxelSectorMesh`, which is the draw item. Chunk meshes stay as inactive data
   holders for collision. A chunk change marks its sector dirty and the merge
   runs on the thread pool.
6. **Brushes.** A brush writes only the voxel samples it changes into a sparse
   override map, updates every cached chunk grid that contains those samples at
   every loaded LOD, and marks the affected chunks dirty. The planet drains dirty
   chunks nearest-first under a 4 ms per-tick budget, so a brush never stalls a
   frame and a chunk keeps its previous mesh while it waits. A version bump makes
   any in-flight job that sampled before the brush stale.
7. **Raycast.** `VoxelTerrain.Raycast` intersects the outer sphere, skips the
   solid core in one step (its surface only exists in the crust shell), and
   marches the near and far shells at 0.4 voxels before bisecting. Edits inside
   the ray disable the core skip, so a carved tunnel still picks.

The mesher and raycast agree on trilinear `SampleDensity`; `SampleVoxel`
returns the exact cell value. Use `IsSolidAt(point)` for a cheap gameplay
inside/outside test.

## `VoxelTerrain`

`VoxelTerrain` is plain data and maths with no ECS or renderer dependency, so a
headless host can simulate the same planet. Construct it from settings:

```csharp
var settings = new VoxelPlanetSettings
{
    Radius = 500f,
    VoxelSize = 1f,
    ChunkCells = 16,
    Seed = 7,
    NoiseAmplitude = 12f,
    NoiseFrequency = 0.03f,
    NoiseOctaves = 3,
    CrustThickness = 8f,
    DetailDistance = 64f,
    ViewDistance = 600f,
    Palette = VoxelPalette.Default,
};

var terrain = new VoxelTerrain(settings);
```

| Member | Meaning |
|---|---|
| `Settings` | validated `VoxelPlanetSettings` |
| `Field` | analytic `VoxelField` |
| `EditedVoxelCount` | overrides written by brushes |
| `HasEdits` / `EditMin` / `EditMax` | whether and where brushes have written |
| `SampleBase(local)` | analytic signed distance, no edits |
| `SampleVoxel(x, y, z)` | exact sample including edits |
| `SampleDensity(local)` | trilinearly interpolated density |
| `SampleGradient(local, epsilon)` | outward normal from the density field |
| `IsSolidAt(local)` | density <= 0 |
| `SampleColor(local)` | depth-band colour with deterministic grain |
| `Raycast(origin, direction, maxDistance, out hit)` | local-space raycast |
| `Apply(VoxelBrush)` | local-space brush; synchronous and deterministic |
| `GetChunkSamples(key)` | cached `(n+2)^3` chunk grid at the key's LOD |
| `ReleaseChunk(key)` | drop a chunk grid that unloaded |
| `CachedChunkCount` | number of cached grids |
| `BuildChunkMesh(key, skirt)` | `VoxelMeshData` for one chunk |
| `EnumerateSurfaceChunks(level)` | brute-force surface set at one LOD (tests/tools) |

`VoxelPlanetSettings.Validate()` clamps values into ranges the mesher and brush
can trust: `Radius >= 2`, `VoxelSize` 0.1..8, `ChunkCells` 4..24,
`NoiseAmplitude <= Radius * 0.4`, `NoiseOctaves` 1..5, `CrustThickness <=
Radius`, `DetailDistance >= ChunkSize`, `ViewDistance >= DetailDistance`.

## `VoxelLodSelection`

The selector is pure and deterministic, so it can be tested without a world:

```csharp
var view = new VoxelLodView(
    Position: new Vector3(500f, 0f, 0f), // planet-local
    DetailDistance: 64f,
    ViewDistance: 600f);

var selected = new List<VoxelChunkKey>();
VoxelLodSelection.Select(
    settings, view, terrain.EditMin, terrain.EditMax, terrain.HasEdits,
    previous: null, selected);
```

| Member | Meaning |
|---|---|
| `Select(settings, view, editMin, editMax, hasEdits, previous, results)` | fill the leaf set for one view |
| `RootLevel(settings)` | coarsest level worth using for this planet |
| `NeedsSkirt(key, selected)` | true when a same-level neighbour is missing |

`VoxelChunkKey` carries the LOD level:

```csharp
var key = new VoxelChunkKey(x, y, z, level);
float size = key.Size(settings);      // metres per chunk edge
Vector3 origin = key.Origin(settings);
int stride = key.Stride;             // 1, 2, 4, ... base voxels
VoxelChunkKey parent = key.Parent;   // one level coarser
VoxelChunkKey child = key.Child(0);  // one level finer, -X -Y -Z corner
```

## Palette and strata

`VoxelPalette` is a depth-ordered set of `VoxelLayer` colours:

```csharp
var palette = new VoxelPalette(
    new VoxelLayer(0f, new Vector3(0.11f, 0.17f, 0.075f)),   // moss
    new VoxelLayer(0.7f, new Vector3(0.17f, 0.11f, 0.065f)),  // soil
    new VoxelLayer(2.2f, new Vector3(0.30f, 0.15f, 0.07f)),   // clay
    new VoxelLayer(6.0f, new Vector3(0.14f, 0.13f, 0.125f)),  // rock
    new VoxelLayer(12.0f, new Vector3(0.065f, 0.07f, 0.08f))); // basalt
```

Depth is measured below the **noisy** base surface, not the nominal radius, so
a pristine dip keeps its topsoil and only material the player actually cuts or
raises exposes a lower band. That is what gives a freshly dug hole its layered
walls. Colour is per vertex; the default is deliberately desaturated and tonal.

## Rendering and draw calls

A chunk mesh is unique, so instancing cannot reduce terrain draw calls. The
planet merges instead:

- Every loaded chunk is an **inactive** element holding a `VoxelChunkMesh`. Capture
  skips inactive elements, so the chunk mesh never becomes a draw item; the
  collision adapter can still read its arrays.
- Chunks are grouped by `(LOD level, sector cell)` with `SectorChunks` chunks per
  edge. One active `VoxelSectorMesh` per group holds the concatenated geometry and
  carries the draw item. The shipped 500 m sample renders 768 chunks as 40 draw
  items.
- A chunk create, remesh or unload marks its sector dirty. The merged arrays are
  rebuilt from the current chunk meshes and swapped in as one update.
- The surface-nets pass and the sector merge run on the thread pool. The game
  thread samples the density grid (a brush rewrites that cache in place, so a
  worker gets a copy) and installs finished arrays; no ECS or renderer state is
  touched off the game thread.
- A per-chunk edit version makes a job that sampled before a brush stale: it is
  discarded and re-dispatched instead of being installed.

`VoxelChunkMesh` and `VoxelSectorMesh` both implement `IMeshRenderable`. Vertices
are chunk-local or sector-local metres and the element carries the origin, which
keeps vertex data small and re-upload cheap after a brush pass. A sibling
`MaterialComponent` supplies the surface material; the mesh itself returns
`Material => null`.

Set `SectorMerging = false` to render per chunk (useful when debugging a seam or
measuring the merge cost), and `ThreadedMeshing = false` to build on the game
thread.

## Collision

`V12.Voxel.Physics` adds `VoxelColliderComponent`, which watches the planet's
chunk events and gives level-0 chunks inside `CollisionRadius` a static
`MeshShape.Custom` body. It references only `V12.Voxel` and `V12-Engine`, so the
voxel package stays physics-free and a headless server can ignore it.

Collision follows the planet's focus anchors too. A vehicle is an engine-level
`ILodFocusAnchor`, so the planet keeps a tight level-0 ring around it and the
collider builds bodies there even when the camera is elsewhere. The anchor's
radius is clamped to `CollisionRadius`, and each anchor's body ring stays one
chunk inside its own detail ring so it never rests on a skirt.

## Focus anchors

One camera is not always the whole story. Any element with a component
implementing `V12.Core.Core.Interfaces.ILodFocusAnchor` gets an extra full-detail
point: the planet unions it into LOD selection, streams its chunks first, and
`VoxelColliderComponent` gives it static bodies.

`VehicleComponent` implements the contract, so cars work with no game code. For
anything else, attach `VoxelFocusAnchorComponent` to the element (no code, fully
WorldML-authorable):

```xml
<Element name="AICar">
  <Component type="VoxelFocusAnchorComponent" Radius="24" />
</Element>
```

Or implement `ILodFocusAnchor` directly if the element already has a component
that knows where it is. `AutoFocusAnchors` turns discovery off; `MaxFocusAnchors`
bounds the count; `AnchorDetailDistance` sets the default radius (two chunks).
The full guide is in [`Docs/LOD_FOCUS_ANCHORS.md`](../Docs/LOD_FOCUS_ANCHORS.md).

## Persistence and replication

The planet is **not persistent** yet. Terrain is rebuilt from `Seed` and the
other settings on load, and brush edits live for the session. For multiplayer,
replicate **brush operations** (center, radius, strength, mode) and replay them
in order; do not stream vertices. `ApplyLocalBrush` is deterministic, which is
what makes that replay safe.

## Deliberate limits

- One planet per `VoxelPlanetComponent`; no planet hierarchy.
- LOD streaming needs a viewpoint. With no current camera it follows the local
  player (tracked XR head, then XR rig root, then a locally controlled player
  component, then the element named `Player`), which is what makes XR work. Call
  `SetViewpoint` or set `AutoViewpoint = false` and `Focus` to drive it yourself.
- Collision is static and level-0 only (see `V12.Voxel.Physics`).
- No persistence of edits and no built-in network replication.
- Settings are read at build time; changing them later does not rebuild.
- The component exposes the default palette only. Custom palettes require
  `VoxelTerrain` directly.

## Run the sample

`V12-Samples/VoxelPlanet` is a first-person walkable planet with Dig / Fill /
Smooth, point gravity and terrain collision.

```powershell
dotnet build V12.Voxel/V12.Voxel.csproj
dotnet build V12.Voxel.Physics/V12.Voxel.Physics.csproj
dotnet build V12-Samples/VoxelPlanet/VoxelPlanet.csproj
dotnet build NovaV2/NovaV2.Host/NovaV2.Host.csproj
.\scripts\run-host.ps1 -Demo VoxelPlanet -UseGame -Xr off
```

See `V12-Samples/VoxelPlanet/README.md` for controls and the renderer-slot
sync commands.

## Tests

Geometry, LOD, streaming, sector merging and raycast invariants live in
`V12.Voxel.Tests`:

```powershell
dotnet run --project V12.Voxel.Tests
```

## Naming

The package is `V12.Voxel`, assembly `V12.Voxel`, NuGet id `Finite.V12.Voxel`.
The collision package is `V12.Voxel.Physics` / `Finite.V12.Voxel.Physics`.
The component namespace is `V12.Voxel.Components`; the data types are in
`V12.Voxel`.

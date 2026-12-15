# V12.Voxel

`V12.Voxel` adds deformable, Astroneer-style planets to V12. The planet is a
signed-distance field, not a mesh: brushes edit density samples, and the chunks a
brush touched are re-meshed into ordinary `IMeshRenderable` geometry.

The package-level guide (settings, component reference, API tables and examples)
is in [`V12.Voxel/README.md`](../V12.Voxel/README.md); this page is the design
and development notes that sit beside it.

`V12.Voxel` depends on `V12-Engine` only. It has no renderer, physics or gameplay
references, so it can simulate a planet on a headless server and let a client
rebuild the same surface from the same seed and edit log. Collision is optional
and lives in [`V12.Voxel.Physics`](../V12.Voxel.Physics/README.md).

```
V12.Voxel/
  VoxelPlanetSettings.cs      radius, voxel size, chunk size, noise, palette, LOD
  VoxelField.cs               analytic sphere + seeded value noise (LOD filtered)
  VoxelTerrain.cs             sparse edits, cached chunk grids, raycast, brushes
  VoxelChunkKey.cs            chunk address including LOD level, voxel key packing
  VoxelLodSelection.cs        octree selection: which chunks exist for a view
  VoxelSurfaceNets.cs         chunk mesher (LOD spacing, border skirts)
  VoxelSectorKey.cs           group of chunks rendered as one draw item
  VoxelSectorBuilder.cs       concatenates chunk meshes into a sector mesh
  VoxelAsyncMesher.cs         thread-pool chunk meshing and sector merging
  VoxelBrush.cs               brush modes, results, hit
  Components/
    VoxelPlanetComponent.cs   ECS glue: streaming, budgets, sectors, tool API
    VoxelChunkMesh.cs         one chunk as IMeshRenderable (data holder)
    VoxelSectorMesh.cs        one merged sector as IMeshRenderable (drawn)

V12.Voxel.Physics/
  VoxelColliderComponent.cs   static Bepu mesh bodies for the near chunks
```

## How it works

**Base field plus sparse edits.** `VoxelField` returns
`|p| - (Radius + noise)`: negative is solid, positive is air. Nothing about the
base sphere is stored. A brush writes only the voxels it changes into a
`Dictionary<long, float>` of overrides, so memory grows with edits, not with the
planet volume.

**Baked surfaces.** The sphere can be replaced by imported geometry: six
cube-face radius maps (`face0.r32` .. `face5.r32`, float32, Blender Z-up axes)
read through the asset resolver by `PlanetSdf`. `VoxelPlanetSettings.Surface`
takes an `IPlanetSurface`; the field then returns `|p| - surface(dir)`, and
`MaxRadius`/`MinCrustRadius` come from the maps' texels so the crust band, LOD
root and raycast core skip follow the real shape. A planet authors it with
`SurfaceMapPath` plus `SurfaceMatchRadius="True"`, which rescales the bake so its
mean radius equals `Radius`. See [`../V12.Voxel/README.md`](../V12.Voxel/README.md#baked-surfaces-imported-planets).

**Levels of detail.** A `VoxelChunkKey` carries a `Level`. Level 0 is the base
voxel lattice; level *L* samples every `2^L`-th voxel and covers `2^L` times the
ground. Vertex positions stay on the base lattice at every level, so two chunks
at the same level remain bit-identical at their shared border. The base noise is
band-limited per level (`VoxelField.SampleBase(p, sampleSpacing)`), so a coarse
ring reads as a smooth version of the fine surface instead of aliasing.

**Selection, not enumeration.** `VoxelLodSelection` walks an octree from a root
level wide enough to cover the planet in a handful of nodes. A node is
subdivided while the viewpoint is inside `DetailDistance * 2^(level-1)`, and left as
a leaf otherwise. The finest ring is `DetailDistance` at full voxel size; each
ring outward doubles the spacing; beyond `ViewDistance` the coarsest level is
emitted, and the coarsest level always covers the whole silhouette. The working
set therefore tracks how much you can see, not planet radius.

`MaxLoadedChunks` is a hard cap: selection stops subdividing at the cap, so a
pathological view degrades to a coarser planet instead of exhausting memory.

**LOD seams.** Within a level, the mesher's quad ownership rules keep chunks
watertight. Across levels, a chunk whose neighbour is at a different level hangs
a short skirt from its open border edges (`VoxelSurfaceNets.AppendSkirts`). The
apron depth scales with `NoiseAmplitude`, because the gap is the detail the
coarser level failed to resolve, not the coarse cell size. Skirts are only
generated for chunks that actually border a missing same-level neighbour, so an
interior chunk pays nothing.

**Streaming.** `VoxelPlanetComponent` diffs the selected set against the loaded
set and streams under a per-tick budget: destroys first, then creates nearest
first. The initial fill uses the same order, so the ground under the viewpoint
(and its level-0 collider) arrives before the far coarse shell. A new chunk is
meshed before it enters the tree, so it never pops in empty. Unloaded chunks
release their cached density grid, so the working set is bounded in memory as
well as in draw calls.

**Focus anchors.** One viewpoint is not always enough. `VehicleComponent`
implements the engine `ILodFocusAnchor` contract, so every active vehicle in the
planet's world is unioned into the selection as an extra detail point: the
planet keeps a tight level-0 ring around each car even when the camera is a
spectator, a free-fly observer or another player. The same list drives the
create priority, so a car's ground streams before the far shell, and
`VoxelColliderComponent` builds static bodies around every anchor, not just the
camera. `AutoFocusAnchors` turns it off; `AnchorDetailDistance` (default two
chunks), `MaxFocusAnchors` (8) and `AnchorScanInterval` (0.25 s) bound the cost.
`RefreshFocusAnchors()` forces a rescan after a runtime spawn. A game can
implement `ILodFocusAnchor` on its own AI car or rolling prop, or simply attach
`VoxelFocusAnchorComponent` to any element and get the same treatment without
touching the voxel packages. Full guide:
[`LOD_FOCUS_ANCHORS.md`](LOD_FOCUS_ANCHORS.md).

**Threaded meshing.** A chunk create or remesh takes the game thread only for
sampling its density grid (and copying that grid, because a brush rewrites the
cache in place). The surface-nets pass runs on the thread pool. Sector merges run
there too. Workers only touch immutable inputs: the settings, the sample copy and
the chunk mesh arrays, which a remesh replaces rather than edits. Completed jobs
are drained on the next fixed update and installed there, so no ECS or renderer
state is ever touched off the game thread. Concurrency is capped by a semaphore
and by a soft in-flight limit, and `ThreadedMeshing = false` restores the old
synchronous path for debugging.

A per-chunk edit version is bumped by every brush. A job captures the version it
sampled; if a brush lands while it runs, the result is discarded and the chunk
is re-dispatched instead of installing a mesh that predates the edit.

**Sector merging.** Every chunk is a unique mesh, so instancing cannot reduce
terrain draw calls. Instead the planet groups chunks by `(LOD level, sector cell)`
and concatenates the group into one `VoxelSectorMesh`. Chunk elements stay in the
tree as inactive data holders: capture skips an inactive element, so the chunk
mesh never becomes a draw item, but the collision adapter can still read its
arrays. `SectorChunks = 4` means up to 64 chunks per draw item; the shipped 500 m
sample goes from 768 chunks to 40 draw items. Any chunk change marks its sector
dirty and the merged arrays are rebuilt on the pool; the chunk-level meshes stay
on the CPU for collision.

**Cached grids.** After a chunk is meshed, its density grid stays in memory. A
brush updates only the affected entries in every cached chunk that contains the
edited voxel, at every LOD that samples it, and marks those chunks dirty.
Meshing then runs without noise or dictionary lookups. That cache is the
difference between a ~20 ms brush hitch and a sub-millisecond one. Edits are
applied to level 0 and visible at coarser levels at their own sample rate; they
become exact again when you walk close enough for the fine ring.

**Budgeted remesh.** A brush marks chunks dirty but keeps the previous mesh on
screen. `VoxelPlanetComponent` rebuilds dirty chunks nearest the brush first,
under a 4 ms per-tick budget. Remeshing never happens inside frame capture.

**Shell-skipping raycast.** The base surface only exists inside the crust shell,
so `VoxelTerrain.Raycast` intersects the outer sphere, skips the solid core in
one step, and marches only the near and far shells. Edits disable the skip when
the ray crosses the edited bounds, so carved tunnels still pick and collide. The
old behaviour (march the whole planet at 0.4 voxels) is still used through the
interior when needed.

**Vertex colour strata.** `VoxelChunkMesh` publishes `MeshColors`, so the
palette is baked per vertex with no texture and no UV unwrap. Depth is measured
against the noisy base surface, not the nominal radius, so a pristine dip stays
topsoil and only cut material exposes lower bands.

## Use it

World file:

```xml
<Element name="Planet">
  <Component type="VoxelPlanetComponent"
             Radius="500" VoxelSize="1" ChunkCells="16"
             Seed="1207" NoiseAmplitude="12" NoiseFrequency="0.03" NoiseOctaves="3"
             CrustThickness="8"
             DetailDistance="64" ViewDistance="600" MaxLoadedChunks="4000"
             SectorMerging="True" SectorChunks="4"
             ThreadedMeshing="True" />
  <Component type="VoxelColliderComponent" CollisionRadius="48" />
  <Component type="GravitySourceComponent" Mu="2452500" SurfaceRadius="500" />
</Element>
```

Code:

```csharp
// Ray from the camera (world space) -> carve where it hits.
if (planet.TryUseTool(origin, direction, radius: 2.4f,
                      VoxelBrushMode.Dig, strength: 0.5f, out VoxelHit hit))
{
    // hit.Point / hit.Normal are world space.
}

// Brush at a world position, no raycast (explosions, scripted craters).
planet.ApplyWorldBrush(worldCenter, radius: 5f, strength: 3.6f, VoxelBrushMode.Dig);

// Headless: drive LOD from a fixed point instead of a camera.
planet.AutoViewpoint = false;
planet.SetViewpoint(localPosition);
// With AutoViewpoint on and no current camera (XR, where the headset camera is a
// renderer node), the planet follows the local player instead.

// Server-side simulation: planet-local brushes, no ECS owner required.
terrain.Apply(VoxelBrush.Fill(localCenter, 3f, 1.2f));
```

Brush modes:

| Mode | Effect | Strength |
|---|---|---|
| `Dig` | adds density, carving air | metres of density |
| `Fill` | removes density, adding ground | metres of density |
| `Smooth` | blends samples toward their neighbourhood | 0..1 blend |

`VoxelBrushResult` reports the changed voxel count and the exact level-0 chunk
bounds that must be remeshed.

## Tuning scale

The three knobs that decide chunk count:

- `DetailDistance` is the radius kept at full voxel size.
- `ChunkCells` is how much ground one chunk covers. At a fixed `DetailDistance`,
  doubling `ChunkCells` halves the LOD ratio and roughly quarters the chunk
  count. Prefer 16 or 24 cells for planets larger than a few hundred metres.
- `ViewDistance` is where refinement stops. Beyond it the coarsest ring covers
  the planet.

Rule of thumb: keep `DetailDistance / (2 * ChunkCells * VoxelSize)` around 2 to 4.
A ratio of 2 puts about `3*pi*4` chunks in every ring, which is a few hundred for
a planet with under ten rings; a ratio of 8 is about 600 per ring and is what
makes a "large planet" feel like a mistake.

## Engine contract additions

Per-vertex terrain colour needs a mesh channel the contract previously lacked:

- `IMeshRenderable.MeshColors` (flat RGBA doubles, optional, null means white).
- `RenderableSnapshot.MeshColors` and the capture/producer plumbing.
- `MaterialDesc.VertexColors`, which the producer sets automatically when a mesh
  publishes colours. NovaV2 maps it to `VertexColorUseAsAlbedo`; a custom shader
  reads `COLOR` as usual.

This is additive. Existing meshes keep the opaque-white colour stream and render
exactly as before.

## Performance

The sample ships a 500 m planet with 1 m voxels, 16 m chunks, 64 m of full detail
and a 600 m draw distance. At rest it keeps about 768 chunks loaded out of 44,104
full-resolution chunks (57x fewer elements, cached grids and CPU meshes), and
sector merging turns those chunks into **40 draw items** (another 19x on the draw
path). Only the sector meshes are uploaded to the GPU; the per-chunk meshes are
inactive data holders.

| Budget | Value |
|---|---|
| Remesh dispatch per fixed tick | 4 ms (sampling only; meshing is on workers) |
| Stream dispatch per fixed tick | 3 ms (16 ms on the initial fill) |
| Chunks dispatched per fixed tick | 8 default, 12 in the sample |
| Sector merges per fixed tick | 4 |
| Mesh workers | 0 = logical cores minus one |

The headless tests are the scale proof and run without a renderer:

| Planet | Settings | Full-resolution chunks | Selected chunks | Draw items |
|---|---|---|---|---|
| 500 m test | 1 m voxels, 8 m chunks, 32 m detail, 200 m view | ~49,000 | 524 | 31 |
| 500 m sample | 1 m voxels, 16 m chunks, 64 m detail, 600 m view | 44,104 | 768 | 40 |

The two rows show the lever that matters: at the same planet size, doubling the
chunk size and doubling the detail radius costs 44k full-resolution chunks
instead of 49k but needs 768 in the working set instead of 524. `ChunkCells` is
the knob that decides how much detail radius one chunk buys, and `SectorChunks`
decides how many of those chunks share a draw item.

Tuning knobs:

- `VoxelSize` is the detail/remesh trade. Bigger voxels mean fewer chunks and
  cheaper remeshes, but a blobbier brush.
- `ChunkCells` trades chunk count against per-chunk remesh cost. Large chunks
  lower draw calls and LOD overhead, but make each edit more expensive.
- `SectorChunks` trades draw calls against the cost of one sector rebuild. 4 to 8
  is the useful range; a larger group means fewer draws but a bigger merge after
  every edit.
- `ThreadedMeshing` and `MesherThreads` move the surface-nets and sector merges
  off the game thread.
- `NoiseOctaves` trades terrain detail against generation cost; the component
  exposes 1..5, default 2.
- `DetailDistance`, `ViewDistance`, `MaxLoadedChunks` bound the working set.

## Collision

`V12.Voxel.Physics` is optional. `VoxelColliderComponent` watches the planet's
chunk events and gives level-0 chunks inside `CollisionRadius` a static
`MeshShape.Custom` body, using the backend's `CreateBody` contract. It only needs
`V12.Voxel` and `V12-Engine`, so the voxel package stays physics-free.

Only level-0 chunks collide, and the component clamps the radius to
`DetailDistance - chunkSize` so a collidable mesh never carries a skirt. A
remeshed chunk destroys and rebuilds its body (the backend has no in-place mesh
shape swap); a brush rebuild swaps only the chunks it touched.

Collision follows every focus anchor as well as the viewpoint, so a vehicle that
the planet refined through `ILodFocusAnchor` also gets static bodies around it.
Each anchor's body ring uses its own `LodFocusRadius` clamped to
`CollisionRadius`, so a tight vehicle ring stays cheap.

The sample adds a `GravitySourceComponent` and a character body. The backend
already grounds character bodies along local gravity, which is what makes a
spherical walk work.

## Limits and next steps

- **No persistence yet.** Terrain is rebuilt from settings on load; edits do not
  round-trip through WorldML. Saving should store the sparse override map, not
  the mesh.
- **No replication yet.** Do not sync chunk vertices. Replicate brush operations
  (center, radius, strength, mode) and replay them deterministically on peers.
  The field and noise are seed-stable for this reason.
- **Sampling stays on the game thread.** A chunk create/remesh copies its density
  grid on the game thread before dispatching the surface-nets pass. Moving
  sampling off-thread needs a per-chunk override snapshot; it is a few hundred
  microseconds per chunk today.
- **Sector rebuilds are whole-group.** A brush that touches one chunk rebuilds
  the merged mesh of its `SectorChunks^3` group. That is the deliberate trade:
  fewer draw items, slightly more merge work per edit. Smaller groups or a
  per-chunk range splice are the next step if edit latency matters more than
  draw count.
- **Collision is static and level-0 only.** A planet that moves or rotates
  re-poses its bodies, but a changing planet shape is a game-side adapter.
- **No baked AO.** The vertex colour stream is ready for it; a corner-solidity
  pass is the natural next addition.
- **Instancing is for scatter, not terrain.** Chunk meshes are unique, so sector
  merging is the draw-call fix. A surface-scatter layer (rocks, grass, props)
  is where mesh instancing belongs and is still absent.

## Development notes

- The mesher and field are deterministic: same settings and edit sequence, same
  mesh. Do not introduce wall-clock or `System.Random` into either.
- Run the geometry, LOD and streaming invariants after any mesher, selection or
  component change:

  ```powershell
  dotnet run --project V12.Voxel.Tests
  ```

  The checks cover level-0 and level-2 seam watertightness, LOD selection bounds,
  surface coverage, skirt geometry, shell-skipping raycasts, edit propagation to
  coarse caches, sector merge concatenation, the shipped sample-scale selection,
  and a headless asynchronous component stream with sector merging.

- A gamepak does **not** carry its V12 package assemblies by default. They come
  from the installed renderer host, or the project can opt one into the pak with
  `<V12PakExtension Include="V12.Voxel" />`, so a stale renderer slot shows up
  as a missing component at parse time (for example `V12.Voxel.dll` absent = no
  planet).
  One command packs every discovered `Finite.V12.*` module and installs any
  assembly a renderer slot is missing:

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/sync-v12.ps1
  ```

  `vcsdk sync` already auto-discovers root-level `Finite.V12.*` projects, so a
  new package needs no SDK edit. Add `-DryRun` to preview, `-Force` to overwrite
  existing assemblies, or `-Renderer novav2` to target one slot.

  Verify a slot against the build that needs it:

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/check-v12-deps.ps1 -Renderer novav2 -IncludePackages
  ```

  The audit lists every expected `V12.*.dll`, flags missing/stale entries, and
  can print the newest `Finite.V12.*` packages with `-Packages`. Refresh the
  whole renderer (host assemblies included) after an engine change:

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/install-novav2-renderer.ps1
  ```

  The three steps are distinct: `vcsdk sync` updates the NuGet feed,
  `tools/sync-v12.ps1` installs missing packages into renderer slots, and
  `tools/install-novav2-renderer.ps1` re-exports the renderer host itself.
  `vcsdk build -r novav2` only copies the already-installed renderer.

- NovaV2 resolves optional packages from its **own** output directory. After
  changing `V12.Voxel`, rebuild the host, not just the sample:

  ```powershell
  dotnet build NovaV2/NovaV2.Host/NovaV2.Host.csproj
  ```

  Otherwise the game keeps running the previous `V12.Voxel.dll` and the change
  appears to do nothing.

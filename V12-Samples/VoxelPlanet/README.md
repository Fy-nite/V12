# Voxel Planet

![Voxel Planet](screenshot.png)

A walkable, fully deformable 500 m planet driven by `V12.Voxel`. One element
carries a `VoxelPlanetComponent`, which streams a distance-lodded set of 16 m
chunk elements around the player. Every chunk is an ordinary `IMeshRenderable`,
so the engine renders the terrain through the same path as any other mesh.

The player is a real physics character body. `V12.Voxel.Physics` turns the near
chunks into static Bepu meshes, and a `GravitySourceComponent` replaces
world-down gravity with a point mass, so the camera, the capsule and the ground
all share one curved frame. Dig / Fill / Smooth rebuilds the chunks it touches,
including their colliders.

Full resolution would be 44,104 chunks. The sample keeps roughly 768 loaded:
64 m of 1 m detail, then 2 m, 4 m and 8 m rings out to a 600 m draw distance,
with a coarsest ring that covers the whole sphere. Those chunks are merged into
**40 sector draw items**, so the planet renders as a few dozen meshes instead of
hundreds. Chunk meshes and sector merges are built on the thread pool; the game
thread only samples a chunk's density grid and installs finished arrays.

## What it exercises

- `V12.Voxel`'s base field, sparse voxel edits and chunked surface-nets meshing.
- Distance LOD: an octree selection over the chunk grid, doubled sample spacing
  per ring, border skirts across LOD seams and per-level noise band-limiting.
- Sector merging: chunks are grouped per LOD level and concatenated into one
  `VoxelSectorMesh`, so the planet is ~40 draw items instead of 768.
- Threaded meshing: surface-nets and sector merges run on the thread pool, with
  an edit version that discards a job that sampled before a brush.
- Streaming: chunks created and destroyed under a per-tick budget, with cached
  density grids released when a chunk unloads.
- Per-vertex strata colour through the `IMeshRenderable.MeshColors` channel.
- `V12.Voxel.Physics`: static chunk colliders kept inside the finest ring, rebuilt
  when a brush changes a chunk.
- Point gravity and a character controller grounded along local gravity.
- Brush raycasting and Dig / Fill / Smooth through `TryUseTool`.
- Budgeted remeshing: a brush marks chunks dirty and the planet rebuilds them
  nearest-first, 4 ms per tick, while the previous mesh stays on screen.

## Controls

| Input | Action |
|---|---|
| Right mouse | Capture / release the pointer |
| Mouse | Look while captured |
| `W A S D` | Walk |
| `Space` | Jump |
| `Shift` | Sprint |
| Left mouse | Dig at the crosshair |
| `E` (hold) | Fill |
| `Q` (hold) | Smooth |
| Mouse wheel | Brush radius |
| `Back` | Reset to spawn |

The HUD reports loaded/selected chunk count, merged draw items, edited-voxel
count and the last stream time.

## Layout

```
Scripts/VoxelPlanetGamepack.cs        registers physics + gravity, pins packages
Scripts/VoxelPlanetPlayerComponent.cs spherical player, camera and terrain tool
Scripts/VoxelPlanetFlyTool.cs         legacy free-fly tool (not used by this world)
Scenes/Main.worldml                   planet, gravity source, collider, player, HUD
```

The world is a 500 m planet with `ChunkCells=16`, `DetailDistance=64`,
`ViewDistance=600`, `SectorChunks=4` and threaded meshing. Raise
`DetailDistance` for more near detail, or `ChunkCells` to buy more detail radius
per chunk. Keep `DetailDistance / (2 * ChunkCells * VoxelSize)` around 2 to 4;
above that the chunk count grows quadratically. Raise `SectorChunks` for fewer
draw items at the cost of a larger merge after each edit; 4 to 8 is the useful
range.

## Run

Build the packages, the sample and the host (the host resolves optional packages
from its own output, so it must be rebuilt after a `V12.Voxel` change):

```powershell
dotnet build V12.Voxel/V12.Voxel.csproj
dotnet build V12.Voxel.Physics/V12.Voxel.Physics.csproj
dotnet build V12-Samples/VoxelPlanet/VoxelPlanet.csproj
dotnet build NovaV2/NovaV2.Host/NovaV2.Host.csproj
.\scripts\run-host.ps1 -Demo VoxelPlanet -UseGame -Xr off
```

`-Xr off` keeps OpenXR from starting, as with every desktop sample.

`-UseGame` is important: without it, `run-host.ps1` prefers an exported
`V12-Samples/VoxelPlanet/bin/VoxelPlanet.exe` if one exists, which may be older
than the source.

If you launch through an installed renderer instead (`vcsdk build -r novav2`),
that renderer slot supplies the V12 assemblies. One command packs every
discovered `Finite.V12.*` package and installs missing assemblies into every
renderer slot:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/sync-v12.ps1
```

Verify with:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/check-v12-deps.ps1 -Renderer novav2 -IncludePackages
```

The gamepak pins `V12.Voxel`, `V12.Voxel.Physics`, `V12.Gravity`, `V12.Basic` and
`V12.Physics` in its static constructor. A pak parses its world before
`IV12Gamepack.Initialize` runs, so a missing pin shows up as
"Unknown component type 'VoxelPlanetComponent'" and silently drops the planet.

## Notes

- The planet is not saved or replicated yet. Reloading rebuilds it from
  `VoxelPlanetComponent` settings plus the startup crater.
- Collision is level-0 only and clamped to `DetailDistance - chunkSize`, so the
  collidable set is skirt-free. A brush rebuild recreates the bodies it touched.
- Meshing, LOD, streaming, sector merging and raycast invariants live in
  `V12.Voxel.Tests`:

  ```powershell
  dotnet run --project V12.Voxel.Tests
  ```

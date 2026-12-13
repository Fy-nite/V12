# Working on V12

This guide covers the day-to-day workflow for changing V12, building it, and keeping the repo boundaries intact.

## Prerequisites

- .NET SDK 10
- Godot 4.7 with C# support when working on `Nova` or `V12Studio`
- `vcsdk` for packaging and running gamepaks
- The sibling checkout layout if you build `V12Studio`:

```
<parent-folder>\V12-Monorepo
<parent-folder>\V12Studio
```

`V12Studio/Directory.Build.props` points at `..\V12-Monorepo` by default. Override `V12MonorepoRoot` or the individual project paths with `-p:` if your layout differs.

## Checkout

Clone the super-repo with submodules:

```powershell
git clone --recurse-submodules https://github.com/fy-nite/V12-Monorepo.git
```

If the submodules are already present but stale, update them from the repo root:

```powershell
git submodule update --init --recursive
```

A change to an engine, Basic, Nova or Paper file is a change in that submodule. Commit it in the submodule first, then bump the gitlink in the super-repo.

## Build

From the monorepo root:

```powershell
dotnet build V12-Monorepo.slnx
```

Run the boundary tests:

```powershell
dotnet test V12.Architecture.Tests/V12.Architecture.Tests.csproj
```

Build the editor through the SDK:

```powershell
vcsdk build -r nova
```

`vcsdk build -r nova` is the supported editor build. It packages `V12Studio` into `V12Studio.v12pak` and places the exe and pak in `V12Studio/bin`.

If you add a new package (for example `V12.Paper`), publish it to the local feed:

```powershell
# Stable version, from Directory.Build.props V12Version
pwsh tools/pack-purr.ps1

# Unique local build: <version>-dev.<UTC timestamp>
pwsh tools/pack-purr.ps1 -Dev

# Explicit version
pwsh tools/pack-purr.ps1 -Version 1.0.1
```

`vcsdk sync --dev` does the same from the SDK.

NuGet caches packages by id + version and will not re-extract a rebuilt package
with an unchanged version. Both pack paths delete the matching
`~/.nuget/packages/<id>/<version>` entries after packing, so a plain restore
picks up the new assemblies. If you use `-Dev`, reference a floating prerelease
range in the consuming project (for example `Version="1.0.0-*"`) or the exact
stamped version; a `1.0.0` reference still resolves to the stable package.

## Repo boundaries

Keep these rules in mind before adding a reference:

- `V12-Engine` must not reference Godot, MonoGame, Nova, Prowl or V12Studio.
- `V12-Basic` must not reference Godot, MonoGame, Nova or V12Studio.
- `V12.Paper` is the only project that should reference Prowl.
- Renderers consume packet DTOs, not live engine components.

`V12.Architecture.Tests` checks the assembly and project graph. If you need to cross a boundary, add a contract to the engine instead of a direct reference.

## Adding a component

Components live in `V12-Engine/Components` (engine-level) or the game code (content-level).

- Derive from `ComponentBase`.
- Add `[ComponentEntry(category, label, ...)]` if it should appear in editors.
- Call `MarkDirty()` after state changes that should render or sync.
- Implement `BuildInspector(IInspector)` if it needs a custom inspector.
- Keep editor-only fields out of serialized state, or mark the element with `EditorOnlyComponent` / `NonPersistentComponent` as appropriate.

Engine UI components live in `V12-Engine/Components/UI`. They are UI model, not Prowl code. `GameRoot` maps them to `UIFrame` nodes; a renderer draws the frame.

## Adding a system or gameplay helper

Gameplay systems live in `V12.Basic/Systems` or in a game assembly, not in `V12-Engine`.

A system that needs a per-frame tick implements `IGameService` and registers with the `Registry`. Use `V12Profiler.BeginZone` for profiling zones, matching the existing systems.

## Adding Paper UI

Paper-specific code belongs in `V12.Paper`, not the engine:

- Paper renderer and canvas bridge
- Paper/Origami widget providers
- Origami components
- Paper palette and inspector helpers

A host opts in by calling `V12.Paper.PaperRegistration.Register(root)`. Do not make the engine auto-register Paper.

## Renderer changes

Read `RendererContract.md` before touching `Nova` or `V12.Monogame`.

- Consume `FrameSnapshot`, `RenderPacket`, `UIFrame`, and `ViewportInfo`.
- New backends implement `V12.Rendering.IRenderer` and are driven by the
  host-assigned `IRenderFramePipeline`; the engine resolves no renderer.
- A packet-based host calls `GameRoot.BuildRenderPacket()` / `CaptureUI()`
  itself after `V12Tick`; the engine no longer builds that feed.
- Never walk the world tree from the render thread.
- Never read or write live components from the renderer.
- Use `SceneQuery` for picking, not mesh readback.
- Key GPU and node caches on array identity and element ids.

Installed renderer slots (`~/.purr/renderers/<id>/<rid>`) supply the V12
assemblies that gamepaks resolve at load time. After adding or changing an
engine package, run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/sync-v12.ps1
```

It packs every auto-discovered root-level `Finite.V12.*` module through
`vcsdk sync` and copies any missing package assembly into every renderer slot,
so a new package needs no SDK or renderer-list edit. `-DryRun` previews,
`-Force` overwrites, and `-Renderer <id>` limits the install. Re-export the
renderer with `tools/install-novav2-renderer.ps1` only when its own host
assemblies changed.

Verify with:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/check-v12-deps.ps1 -Renderer novav2 -IncludePackages
```

`vcsdk sync --dev` updates the NuGet feed; it does not refresh an installed
renderer slot. To rebuild slots too, pass `--build-renderer <id>` (repeatable
or comma-separated; bare builds every known renderer) with `--rid <rid>`
(comma-separated or repeated; default host RID):

```powershell
vcsdk sync --build-renderer novav2 --rid win-x64,linux-x64,linux-arm64
```

This builds after the pack phase from the same synced source and version:
dotnet single-file publishes for Rockstar and the windowless
`V12.Headless` host, and a Godot headless export for NovaV2 using the preset
matching each RID in `NovaV2.Host/export_presets.cfg` (found via `--godot`,
`$GODOT`, or PATH), followed by the missing-assemblies fill and verification.
NovaV2 RIDs without a preset (today anything macOS) fail before packing with the
available RIDs listed. `vcsdk sync --list --build-renderer <id> --rid <rid>`
prints the plan without building.

## Large UI and frame hitches

UI mesh generation runs on the tick/presentation thread (`FrameHost.Render` ->
producer `TryBuild` -> `PaperUiDrawBuilder.Append`), so a large UI used to hitch
every frame the scene was dirty: `Append` re-hashed all UI meshes per submitted
frame, and any render-affecting change marks the UI dirty. `Append` now memoizes
the last `PaperFrame` by identity (Paper allocates a fresh frame per layout), so
an unchanged UI costs a cached re-append. For UI that changes constantly at high
cost, set `FrameHostOptions.UiRebuildMinIntervalSeconds` (e.g. 0.1) to coalesce
re-layouts; the simulation keeps ticking at full rate and the UI catches up at
that cadence (`ForceFrame` bypasses). Hosts that want a loading screen during
the first heavy layout can gate their overlay on `FrameHost.IsUiReady` (flips
once a frame with non-empty screen UI has been submitted). The
`Runtime.FrameHost.CaptureUi` / `Runtime.FrameHost.Build` Tracy zones split
layout cost from mesh-building cost when measuring a specific project.

## Profiling

The engine is instrumented with Tracy through
`V12.Core.Diagnostics.V12Profiler`. Every member is a no-op unless the build
defines `TRACY`. The root `Directory.Build.props` turns the `V12Tracy`
property into that define for every chained project, so the supported opt-ins
are:

```powershell
# Everything sync packs (and any renderers it builds) gets Tracy zones:
vcsdk sync --tracy

# A single local build:
dotnet build V12.Basic/V12.Basic.csproj -p:V12Tracy=true

# A Godot editor/export build (Godot builds the C# project itself):
$env:V12Tracy = "true"
```

`vcsdk sync --property <name=value>` passes arbitrary MSBuild properties
through the same pack/publish pipeline (and to Godot's C# build through the
environment). `tools/pack-purr.ps1` packs with `-p:V12Tracy=true` as well.
Below-engine packages that cannot reference the engine profiler (`V12.Audio`,
`V12.Voice`) carry a small internal `V12Trace` shim with the same semantics;
Tracy-CSharp is a conditional (`V12Tracy=true`) package reference there, so
non-Tracy builds pay nothing.

Connect the Tracy viewer, then look inside `GameRoot.FixedUpdate`: physics runs
on the fixed tick through the registered `PhysicsLocomotionSystem`, not in
`V12Tick` directly. The simulation reports under one `Physics.*` band
(`V12Profiler.Colors.Physics`):

| Zone | Covers |
|---|---|
| `Physics.Locomotion.Update` | the physics service: step plus the per-world pose sync |
| `Physics.Locomotion.Step` | the backend step |
| `Physics.Step` | the Bepu step, with a substep count |
| `Physics.Substep.*` | gravity snapshot, damping/rotation locks, `Simulation.Timestep` |
| `Physics.Step.UpdateGrounded` / `.UpdateTriggers` | ground probes and trigger pairs |
| `Physics.CreateBody` / `.CreateShape` / `.DestroyBody` | body and shape lifetime |
| `Physics.Raycast` | backend raycasts (grabber and gameplay) |
| `Physics.PlayerRig.*` | input sample, body-step read/apply, motion mode |
| `Physics.Grabber.*` | aim raycast and held-body servo |
| `Physics.PlayerViewRig.*` | post-step camera and XR-origin follow |

Plots: `Physics Bodies`, `Physics Statics`, `Physics Triggers`, `Physics
Substeps`, `Physics Trigger Pairs`, `Physics Ground Probes`, `Physics Mesh
Triangles`.

The other packages read as their own bands: `Vehicle.Step`,
`Voxel.Chunk.Build` (with `Voxel Vertices` / `Voxel Triangles` plots) and
`Voxel.Brush.Apply`, `Gravity.Orbital.*`, `Skeletal.Pose.Compose` /
`Skeletal.Ik.*`, `Pak.Load` / `Pak.Build`, `Host.Start`, `Paper.*`,
`Runtime.FrameHost.*` (`CaptureUi` / `CaptureFrame` / `Build` / `Submit`),
`Basic.<System>.Update`, `Editor.*`, `NovaV2.*` / `Rockstar.*` submits, and
the below-engine `Voice.*` / `Audio.EffectChain.Process` shim zones.
`GravityField.SampleAcceleration` stays unzoned on purpose: it is a per-body
call and the physics gravity snapshot zone already times that loop.

Add a zone with
`using var _zone = V12Profiler.BeginZone("Name", V12Profiler.Colors.Physics);`.
Source locations are cached per call site, so a zone on a per-frame path
allocates nothing after its first call. Do not wrap a per-body loop body in its
own zone; time the loop once and add a plot for the count instead.

## Testing

The repo has two test styles:

- `V12.Architecture.Tests` uses xUnit and NetArchTest to protect boundaries.
- Older harnesses (`V12.Bindings.Tests`, `V12.Pak.Tests`, Contract tests) are console `Exe` programs that print PASS/FAIL and return an exit code.

Run the architecture tests before sending a change. If a boundary test fails, fix the reference or update the contract; do not add an exception without a documented reason.

## Hot reload loop

For a game project under `--game`, run NovaV2 with `--hot-reload` to compile C#
and rebuild the world on save:

```powershell
.\scripts\run-host.ps1 -UseGame -HotReload -Xr off
```

This is a scene reload for local development; see `Docs/HOT_RELOAD_NOVAV2.md`
for the collectible assembly, gamepak lifecycle, and current limits.

## Common pitfalls

- Adding a project from two different paths creates two assembly identities. Reference the same path everywhere.
- The Paper renderer/UI implementation lives in `V12.Paper`; backends that draw Paper frames or use world-canvas surfaces must reference `V12.Paper`. `V12-Engine` still references Prowl only for the Origami code-editor contract (`ICodeEditor`, `CodeLanguages`), which is tracked for removal.
- Godot's `PluginLoadContext` requires the same assembly instance at runtime. Do not load a second copy via `Assembly.LoadFrom`.
- `.uid` files are Godot artifacts. They are not needed by the .NET build.

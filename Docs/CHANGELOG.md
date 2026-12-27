# Changelog

All notable engine and tooling changes. The gameplay-facing rules live in
[`BUILDING_GAMES.md`](BUILDING_GAMES.md).

## [Unreleased]

### World URIs, physics collision masks, and per-world sync opt-in

- **World URIs and listing** (`V12-Engine/Core/Worlds/WorldUri.cs`,
  `WorldInfo.cs`): `world://{id|name|@focused|@persistent}` addresses a world;
  optional `/entity/{id-or-uid}` and the binding tail
  `/component/{id}/property/{name}` are shared with `BindingContext.ParseUri`.
  `v12world://` is accepted as an alias and canonicalised to `world://`.
  `WorldManager.ListWorlds()` / `GameRoot.ListWorlds()` return a
  `WorldInfo` snapshot (canonical + name URI, state, physics mask, sync flags,
  element count); `TryResolveWorldUri` / `TryResolveUri` are pure reads that
  return the element with its owning world and never reparent, move or track.
  `World.WorldName` is now a validated property (empty/whitespace rejected)
  raising `World.NameChanged`; sessions update their descriptor and
  `WorldManager` raises `WorldRenamed`. `WorldOpened`, `WorldClosed`,
  `FocusChanged` and `WorldSession.StateChanged` cover session lifecycle.
- **Explicit cross-world moves only**: `World.AddElement` now refuses an element
  owned by another world (as `AddChild` already did). `GameRoot.TransferElement`
  is the sanctioned move: untracks it from the old world and adds it to the
  target (optionally under a parent there), preserving component instances.
  Session tracking (`TrackComponentForSessions`/`RemoveComponentForSessions`)
  uses strict ownership instead of the focused-world fallback.
- **Physics collision masks**: `PhysicsBodyDesc.CollisionMask` (0 = unrestricted)
  filters contacts, trigger pairs, raycasts, ground probes and masked
  `IPhysicsBackend.Raycast(..., mask, ...)` calls in the Bepu backend.
  `IPhysicsBackend.SetCollisionMask` updates a live body in place (no rebuild).
  Each `WorldSession` gets its own auto-assigned `PhysicsMask` bit, so bodies in
  different worlds never collide unless masks overlap;
  `PhysicsBodyComponent.CollisionMask` overrides the session mask per body.
  `PhysicsLocomotionSystem` stamps masks (including voxel chunk colliders) and
  releases the bodies of worlds that stop being processed (paused/hidden), so a
  paused world stops colliding with running ones; they are recreated from the
  element poses on resume. `BepuPhysicsBody.Wake` now resets sleep candidacy so
  a teleported resting body is not immediately put back to sleep.
- **Runtime player mask**: `SpawnPlayer3D` stamps the player body with the
  focused world's mask once at spawn; focus changes never rewrite it.
  `GameRoot.SetPlayerPhysicsMask` / `GetPlayerPhysicsMask` change it at runtime,
  and `PlayerAnchorComponent` keeps its anchor body on the player's mask.
- **Replication opt-in**: `WorldSession.SyncEnabled` (default true) excludes a
  session from the legacy global tracker and session component tracking;
  `LocalOnlyComponent`/`NonPersistentComponent` subtrees are now also skipped
  for runtime `AddComponent`/`RemoveComponent`, for `SyncChannel` registration,
  and for `SyncRegistry.Default` (a value claimed by a session channel leaves
  the legacy default registry). `WorldSession.SuppressReplication` /
  `ClearReplicationSuppression` hold back an element's pose, `[Sync]` polling
  and scoped `SyncValue` flushes until cleared.
- **Tests**: `WorldUriTests`, `WorldListingTests`, `CrossWorldIsolationTests`,
  `PhysicsMaskTests`, `ReplicationOptInTests`, and the headless two-client
  `DoorwayMilestoneTests` (avatar swaps to the room mask, falls through the
  main floor to the room floor and stops replicating while the door frame keeps
  syncing, then resumes on the way out).

### Sky shader: vivid, multi-colour Milky Way band

- `V12.Simulation/Shaders/sky.glsl`'s `galaxyColour` now layers an indigo/violet
  base, hot magenta and rose nebulae, cyan/teal outer haze, and a gold/amber
  core driven by an extra rotated fbm field, with higher density and a small
  saturation lift. The existing four magnitude layers of stars are unchanged.

### Avatar parts: per-part Blender sources for parallel contributor work

- The monolithic authored avatar scene is split into one `.blend` per
  part under `V12.Avatar/Source/parts/<folder>/<id>.blend`, with part
  metadata stamped as the `v12_part` scene property, plus a linkable
  `avatar_reference.blend` for context while editing. Different
  contributors now edit different files in parallel; same-part edits
  rebase-and-redo instead of colliding on one binary.
- New tooling in `V12.Avatar/Tools/`: `split_parts.py` (monolith ->
  per-part blends, monolith unmodified), `export_one.py` (one part ->
  GLB + sorted `parts.json` upsert with fresh hash, loud failure token),
  `stamp_part.py` (metadata for new parts), and `build_parts.ps1`
  (build one part with `-Part <id>` or all). `export_parts.py`'s
  `main()` is now `__main__`-guarded so the others can import it.
- Generated part GLBs are committed under `V12.Avatar/Samples/parts/`.
  Sources are origin-centred on their anchor point; exported geometry
  bounds are identical to the monolith export (8 of 11 GLBs
  byte-identical, 3 differ only in float rounding). A stamped `offset`
  (metres, bone space) is emitted as manifest `offsetX/Y/Z` for the
  runtime to apply at assembly, so placement fixes need no remodel.
  Blends and part GLBs are
  Git-LFS tracked via subtree `.gitattributes`. Contributor guide:
  `V12.Avatar/Source/README.md`, full part-building walkthrough in
  `Docs/AVATAR_PARTS.md`.

### Shader reflection derivation, structured framing, Rockstar custom-shader parity

- Canonical GLSL reflection (`parameters`/`textures`) is now derived from the
  shader's `uniform` declarations by the new `GlslUniformScanner`
  (`V12-Engine/Core/Rendering/`) at registration, in declaration order.
  Hand-written manifest lists are still accepted but must match the
  derivation exactly; arrays, uniform blocks, `layout(...)` and non
  `sampler2D` samplers fail with line numbers. The registered version of a
  canonical GLSL shader is a hash of its source (no manual bump). Paper's
  five manifests dropped their duplicated reflection lists.
- Pipeline framing moved out of the GLSL `// v12-render-mode:` comment into
  structured manifest data (`framing`: `blend`, `cull`, `depthTest`,
  `depthWrite`, `lit`), carried on `ShaderProgram.Framing` and copied into
  `MaterialDesc` for custom gameplay materials. NovaV2's transpiler emits
  Godot `render_mode` from it; the legacy comment still works for
  code-created programs, and supplying both is an error. New
  `BlendMode.PremultipliedAlpha` covers Paper's premultiplied UI blending.
- Rockstar now binds custom surface-shader uniforms and samplers by
  reflection name through per-material (and per-draw-override)
  `R3D_LoadSurfaceShaderAlias` shader aliases, matching NovaV2's
  per-material `ShaderMaterial` state. Unsupported source languages and
  shader load failures are contract rejections on Rockstar instead of
  silent fallbacks to the default material. Covered by derivation,
  framing and transpiler tests in `V12.Architecture.Tests`; Rockstar
  binding is compile-verified only (needs a windowed run).

### Canonical GLSL shader authoring (`backends.glsl`, NovaV2 GLSL-to-Godot transpiler)

- Shaders are now authored in one canonical V12 surface GLSL dialect (single
  source, `void vertex()`/`void fragment()`, R3D built-in names such as
  `POSITION`/`TEXCOORD`/`METALNESS`) that every backend accepts. Rockstar
  passes it to R3D surface shaders verbatim; NovaV2 translates it to GDShader
  in `CreateShader` via the new `GlslToGodotTranspiler`
  (`NovaV2/NovaV2.Shared/Shaders/`), so games and paks never know which
  backend consumed the shader. This reverses the GDShader-authoring decision
  in `Docs/SHADERS.md`, which now documents the subset and mapping table.
- `.v12shader` manifests reference their source by a top-level `glsl` path
  to a sibling `.glsl` file (resolved relative to the manifest by
  `ShaderAssetLoader`, or from the matching embedded resource by the owning
  library), so shaders keep real file/LSP support instead of JSON-escaped
  strings. `ShaderAssetRegistry` prefers that over the legacy inline
  `backends` object (`glsl`/`godot_spatial`/`godot_canvas_item` source
  strings, kept as deprecated fallback; NovaV2 still pass-through accepts
  `GodotSpatial`/`GodotCanvasItem` programs). Pipeline framing was
  originally a `// v12-render-mode:` GLSL comment; it is now structured
  manifest data (see the entry above).
- The transpiler rejects constructs outside the subset with line-numbered
  errors instead of miscompiling: strict GLSL plumbing (`#version`,
  `layout(...)`, `gl_Position`, `main()`), `light()`, wrong-stage or
  helper-function built-in use, `TANGENT.w`, instancing/matrix built-ins
  with no Godot equivalent, and R3D auto-fetch controls.
- Paper's five built-in shaders (`paper`, `text`, `paper_world`,
  `text_world`, `world_flat`) migrated from `godot_spatial` to canonical
  GLSL (manifest version bumped to 2); the stale `paper.gdshader` copy is
  removed. The world variants use direct local-space `POSITION` instead of
  `world_vertex_coords` + `inverse(MODEL_MATRIX)`, which transpiles to the
  same NovaV2 vertex math and is also correct on Rockstar. Covered by
  `GlslToGodotTranspilerTests` and corpus assertions in
  `V12.Architecture.Tests`.

### Avatar first-person head hiding (`AvatarFirstPersonViewComponent`)

- New `V12.Avatar` component that hides configured avatar slots (default
  `Head,Face,Headwear`) from the local player's first-person views by writing
  `RenderFilterComponent.ExcludedViewIds`. Mirrors and other views keep drawing
  them, and hands, held items and the rest of the body are untouched because
  only the listed slots are targeted.
- Views resolve automatically to the active camera simulated by this peer, or
  from an explicit `ViewIds` list. While an XR tracking service is registered
  it falls back to deactivating the slots, because the headset camera owns that
  view (`HideInXr`).
- `WorldSession.IsSimulatedLocallyInTree` centralizes the ancestor-authority
  walk now used by `LocalViewOverrideComponent` and the avatar component.

### Per-view render exclusions (`RenderFilterComponent.ExcludedViewIds`)

- `RenderFilterComponent` gained `ExcludedViewIds`: view element ids this
  element is hidden from. Unlike `ViewId` (render in exactly one view), the
  element keeps rendering in every other matching view, so one object can be
  invisible to a player's first-person camera while a mirror or
  picture-in-picture view still draws it.
- `RenderableSnapshot` carries the exclusion list; `RenderViewFilter`
  resolves it to the remaining views and `RenderFrameProducer` emits one draw
  item per view with `DrawItem.ViewId` set. Renderers need no changes.
- Applies to mesh and sprite draw items (the items that already honor
  `ViewId`). Lights and particles are not view-routed. View ids remap on world
  copy together with `ViewId`.

### Engine networking upgraded to LiteNetLib 2.1.5

- Bumped `V12-Engine/V12.csproj` from `LiteNetLib` 1.1.0 to 2.1.5. The engine
  keeps the full multi-channel `NetManager` transport (`ChannelsCount = 3`:
  reliable ordered lifecycle, sequenced state and raw voice) rather than the
  simplified single-channel `LiteNetManager` API.
- Updated for LiteNetLib 2's removal of `NetPeer.EndPoint`: `NetPeer` is itself
  an `IPEndPoint` in 2.x, so host logs and endpoint checks use the peer directly,
  and `RemoteMessage.EndPoint` snapshots `peer.Address`/`peer.Port` instead of
  holding the live peer object. Wire helpers and paced-send comments now refer
  to 2.x constants (`NetConstants.DefaultWindowSize` is still 64).
- Networking and voice architecture tests pass on 2.1.5, covering host/client
  snapshot exchange, scoped sync values, voice frames, delivery selection and
  per-peer MTU escalation.

### Generic rail vehicles: dynamic carriages, derailing, couplings, drivable trains

- Added `V12.Vehicle.Rail` (inside `V12.Vehicle`) as a generic guided-vehicle
  layer, not train-specific: trains, trams, monorails, ski lifts and coasters
  all use the same rail and carrier components. New docs: `Docs/RAIL.md`.
- `RailPath` compiles cubic Bezier and straight segments into an
  arc-length-parameterised curve with `Sample(s)` frames (position, tangent,
  right, up, curvature, authored roll) and `Project(point, hint)` nearest-point
  queries with a hint window for self-crossing tracks.
- `RailTrackComponent` + `RailPointComponent`: track from ordered child points
  with `TangentIn`/`TangentOut` handles and `RollDegrees`; editing a point
  rebuilds the path and bumps `Version`. `Closed` loops and `Gauge` are
  supported. `RailTrackRenderComponent` sweeps two rails (or a single beam)
  plus optional sleepers into a `MeshComponent` (`Shape = Custom`) and
  regenerates the mesh when the track changes, so rails can be reshaped live.
- `RailCarrierComponent` + `RailGuideDynamics`: every carriage is a normal
  dynamic body guided by per-wheelset rail-side normal springs (with preload),
  a lateral flange spring and an explicit roll servo for single-beam guides
  (`Gauge = 0`). Lateral force is capped at `DerailRatio × wheelset load`;
  exceeding it (or the upstop `MaxDownForce`) derails the carrier
  (`LateralForce` / `LostContact` / `Scripted`) and leaves it as an ordinary
  falling rigid body. `PlaceOnTrack`, `Rerail`, `RerailAll`, `Derail` and the
  `Derailed`/`Rerailled` events drive recovery. Placement uses two-point chord
  alignment so long cars sit on curves without spawning preloaded.
- `RailMotorComponent`: drivable motor reusing `IVehicleInputSource` /
  `VehicleIntent`, capped by motor power and wheel/rail adhesion, with
  brake-at-stop reverse, static hold on grades, and an empty-driver parking
  brake that no longer maps into reverse. Exposes throttle/brake/reversing and
  carrier telemetry for cab dashboards.
- `RailCouplerComponent` + `RailConsistComponent`: ball-socket couplers between
  carriages at rail height with force cap and break distance (a derailed
  carriage tears its coupling off past the limit); consist grouping for
  telemetry and re-railing. `SpawnTrain` relaxes coupled spawn poses so anchors
  start coincident.
- `RailBuilder` + `RailCarriagePreset`: `SpawnRailLoop`, `SpawnRailTrack`,
  `SpawnCarriage`, `SpawnTrain`, and `Loco` / `Coach` / `Tram` presets. Tests
  cover path sampling/projection, live rebuild, guidance, adhesion-capped
  traction, braking, curve holding, high-speed derailing, single-beam roll,
  and a built coupled consist driving around a loop.
- Added `V12-Samples/TrainDemo`: a dusk station beside a 32-point elevated wavy
  loop with trestle pillars, a platform the player spawns on in reach of the
  cab, a coupled locomotive + two coaches driven with the standard seat and
  intent pipeline, a telemetry HUD and a `T` station reset. Supporting API for
  resets: `RailCarriageInstance.HomeDistance`, `RailCouplerComponent.ResetLink()`
  and public `RailBuilder.RelaxCoupledPoses(...)` (moves bodies and elements so
  re-placed carriages do not start with preloaded couplers).

### NovaV2 host fallback camera no longer steals bootstrap-built scenes

- `NovaV2Runtime.EnsureWorldCamera` now gives bootstrap-built worlds a short
  grace period and withdraws its fallback `GameCamera` as soon as the world
  supplies its own view (a player rig or any other camera). Previously the
  fallback was added at startup when the loaded world still contained only a
  bootstrap element; when the scene's own `IsCurrent` camera appeared a tick
  later there were two current cameras, `PlayerViewRigComponent` correctly
  yielded to the host camera, and the static fallback framing at the origin
  won the screen (mouse look appeared dead) - the same bug class as the
  earlier `AutoMainView` removal. `Tick` re-checks every 15 frames.
- `TrainDemo` also releases any host `GameCamera` fallback before building
  its player, so the demo is correct even against a stale host binary.

### Rail point rotation now banks the track frame

- A rail point element's rotation previously only rotated its Bezier handles,
  so with zero handles (straight segments) - or handles along the forward
  axis - rotating a point did nothing at all. The point's world Y axis is now
  passed through as an up hint (`RailPathPoint.UpHint`): the frame up is
  interpolated from neighbouring hints and projected perpendicular to the
  tangent, so rolling a point around the track direction banks the rail
  there. `RollDegrees` stacks on top of the hint. Unrotated points keep the
  exact previous world-up frame. `RailTrackComponent` change detection
  includes the up hint, so a pure point rotation rebuilds the path and mesh.
  Covered by `PointRotation_BanksTheTrackFrameAtThatPoint` and
  `UpHintAndRollDegrees_StackInTheFrame`.
- A rotated rail point now also steers the curve tangent, not just the bank:
  any handle left at zero is derived from the point's forward axis scaled to
  a third of the segment chord (`RailPathPoint.ForwardHint` /
  `OrientHandles`, set by `RailTrackComponent` for points with a non-identity
  local rotation). Pitching a point climbs/dives through it and yawing
  steers, so a coaster can be laid out by duplicating point elements in
  order and rotating each one, with no handle editing. Unrotated points keep
  straight segments between their positions, and explicit handles always
  win. Covered by `PointPitchAndYaw_SteerTheTangentAtThatPoint`.

### Physics bodies work nested, not just at the world root

- `PhysicsLocomotionSystem` no longer assumes `PhysicsBodyComponent` elements
  sit at the world root. Primitive colliders are created at world scale (a
  1 m box under a 2x group now simulates as a 2 m box instead of resting at
  half height), in the normal, socket-suspended and replicated-follower
  creation paths alike.
- A nested dynamic body rides authored motion of its parent chain: when the
  nearest body-bearing ancestor is a pure transform group or a
  static/kinematic element, the parent delta since the last tick is applied
  to the body pose so parent motion is no longer silently cancelled by the
  local write-back. Carry is positional (velocity is not injected, which
  would double-integrate against next tick's carry), so a carried body's
  reported velocity excludes parent motion while the parent moves. Under a
  dynamic ancestor the body stays independent physics - use a joint to
  follow it.
- `ContinuousKinematicMotion` movers now publish step velocity while nested
  (previously only root elements took the velocity-driven path and nested
  movers were teleported), and the legacy kinematic + `LocomotionComponent`
  character mapping no longer requires a root element. The character branch
  also restores the authored *world* rotation to the backend instead of the
  parent-local rotation.
- `PhysicsBodyComponent` documentation no longer tells authors to keep
  simulated bodies at the world root; the remaining unsupported layout is a
  sheared/mirrored ancestor. Covered by `NestedPhysicsBodyTests` (spawn
  under a rotated parent, scaled-parent collider size, moving-parent carry,
  nested continuous kinematic velocity, nested legacy character).

### Parked cars hold on slopes; empty braked cars no longer map into reverse

- `VehicleDynamics` now applies a static hold at near-zero contact speed: a
  grounded wheel cancels its share of the gravity component along the contact
  plane, using brake/handbrake capacity for the along-forward part and static
  tire grip for the sideways part. A braked car stays put on a 15-20 degree
  slope instead of creeping downhill, and still slides if friction or brake
  force cannot hold it.
- `AutomaticDrivetrain` no longer engages reverse from the brake-at-stop
  mapping while the handbrake is held. The empty-vehicle brake gate sets both
  brake and handbrake, so an unmanned parked car now brakes instead of being
  mapped into reverse.

### Contract NuGet dependencies work against local Purr feeds (`Finite.V12.All`)

- Contract projects can reference the dependency-only `Finite.V12.All`
  metapackage through `NuGetDependencies` instead of installing `.coi`
  packages or staging `V12*.dll` under `bin/`/`obj/`. `ccl restore` now looks
  in `$(PURR_HOME)/packages` (where `vcsdk sync` publishes `Finite.V12.*`),
  local `nuget.config` directory sources and the local NuGet caches before
  falling back to nuget.org, resolves metapackage/transitive dependencies
  from each `.nuspec`, and extracts `lib/`, `ref/` and `runtimes/`.
- Restored assemblies are wired into compilation (`[ClassBinding]` modules,
  `<ClrImport>` types and `Path:` names, `LinkAssemblies`/`<AssemblyRef>`
  simple names) for both `ccl` and the language server. `ccl build` /
  `ccl check` / `ccl pack` auto-restore whenever `.purr/nuget/restore.lock.json`
  is missing/stale or any package file has disappeared, and restore failures
  abort with clear errors instead of cascading compiler explosions. See
  `Contract/docs/ctproj.md` and `Docs/CONTRACT_BINDINGS_PACKAGE.md` §4b.
- `vcsdk new contract` and `templates/mygame` now scaffold a `contract.ctproj`
  referencing `Finite.V12.All` (version read from `~/.purr/sdk/V12.props`
  when available) with `LinkAssemblies: ["V12", "V12.Basic"]`; the scaffold
  uses `V12.Log.Info` instead of the undefined bare `Log`. Fresh projects
  build after `vcsdk sync` with no `ccl install` step.
- Contract-side compiler fixes included: compiled facade modules preserve
  instance methods on field-less CLR types (and stale facade packages no
  longer produce cascading validation errors), `<ClrImport Path: "X.dll">`
  resolves from the project's reference assemblies when not next to the
  script, and runtime CLR-import registration falls back to already-loaded
  assemblies.

### Built paks ship compiled code only: single .orbt bundle + precompiled C# components

- `vcsdk build` for Contract projects now stages a clean copy of the game
  (no `.ct`/`.cs` sources, no `.purr` packages), drops the single
  `ccl build` bundle in as `scripts/main.orbt`, and precompiles
  `scripts/**/*.cs` components into `paks/V12CSharp_<project>.dll`. The pak
  manifest lists the bundle as its only script, so the loader registers it
  as an `ObjektRTGamepak` (`IV12Gamepak`) and runs it with no host-side
  recompile — a built game no longer depends on the renderer's embedded
  Contract compiler matching the SDK's. Source-mode packing remains the
  fallback for library projects, explicit manifests, and standalone SDK
  builds. This also fixes built paks silently shipping the ~15 MB facade
  package from `.purr/` (a test game dropped from 16 MB to ~260 KB).
  The staging step reports the bundle entry `FindEntry` will run and warns
  when a bundle carries more than one `Main` type (only the first runs).
  Component contracts declared in the same script (`Contract X:
  ComponentBase`) register into `ContractComponentRegistry` when the bundle
  (or a source gamepak) loads, so they stay attachable in built paks; the
  gamepak entry contract itself is not registered as a component. Bundles
  can also use the .NET lifecycle shape: a contract implementing
  `IV12Gamepack` (or declaring both `Initialize`/`OnStart` hooks) is driven
  phase-by-phase like a C# gamepak on one allocated instance, with
  `on_awake` accepted as the Initialize alias; static `Main` remains the
  fallback for plain exe bundles. `Type=lib` projects ship their bundle the
  same way when it carries such an entry. A bundle with no entry at all now
  warns at load instead of reporting a silent successful start.
- `V12PakBuilder` manifest discovery now prefers compiled scripts
  (`*.orbt`/`*.oil`/`*.oir`) over same-stem `.ct` sources so a directory
  carrying both registers the bundle once, and no longer packs `.purr/`.
- Contract-side fixes that the bundle path exposed (see the Contract
  submodule changelog): type-rooted instance access
  (`GameRoot.SelectedWorld.AddElement(...)`) now lowers through the static
  `Instance` hop instead of a nonexistent local; ClrImport static
  property reads dispatch through the native resolver (which gained a
  static property/field fallback); compiled-facade reconstruction handles
  the tokenized `@Type`/`=`/value attribute encoding (it previously read
  `"="` as the CLR type name, corrupting every facade call, e.g.
  `call =..ctor`); the static linker's pool compaction remaps instruction
  operands; and `CallMethod` prefers a loaded module's method over the
  native chain so a host assembly's `Program.Main` can no longer hijack a
  bundle's entry point. `CSharpScriptCompiler` now honours its explicit
  reference assemblies (the parameter was ignored), which build-time
  component compilation relies on. Safe-access (`?.`) on ClrImport facade
  fields now dispatches through the native resolver instead of emitting an
  unresolvable `ldfld` (game scripts fetching the registered `UIBuilder`
  via `Registry.Get("UIBuilder")?.ServiceInstance` failed to load), and
  `as` casts to ClrImport types pass the external object through instead
  of yielding the interpreter's `isinst` 0/1 flag.
- Source-mode Contract gamepaks now hot-reload: `ContractGamepack` watches
  its `.ct` file (on by default, `watch: false` to disable — the
  `CSharpGamepack` analogue) and the per-frame tick pumps
  `ContractHotReloader`, so saving a script recompiles and re-runs its
  entry on the game thread (a broken save keeps the previous module).
  `IV12GamepackLifecycle.OnStop` disposes the watcher. Only the path the
  gamepak was loaded from is watched — built paks ship compiled `.orbt`
  bundles and are unaffected. A script that fails its first load still
  gets its watcher + tick before the failure is rethrown, so fixing and
  saving retries live. Regression checks in `V12.Bindings.Tests`.
- NovaV2 `--game --hot-reload` now drives Contract projects: the host
  discovers the entry script (`contract.ctproj` `Main`, else
  `scripts/main.ct`, else the only `.ct` under `scripts/`) and starts it
  as a watched `ContractGamepack` after the world is selected. With no
  `<game>/Scenes/Main.worldml` and no `--world`, a single world file under
  `worlds/` is used instead. The hot-reload service tracks the entry
  gamepacks and stops their watchers on dispose; C# recompiles/world
  rebuilds do not re-run the Contract entry.

### Bindings move to the monorepo root; `ccl bindgen` facades for all of V12

- `V12.Bindings` (and `V12.Bindings.Tests`) moved out of the `V12.Basic`
  submodule (`V12.Basic/libs/`) to top-level `V12.Bindings/` at the monorepo
  root, next to the other `V12.*` modules. Assembly, namespace and package id
  (`Finite.V12.Bindings`) are unchanged; `$(V12BindingsProject)`, the solution,
  `pack-purr`/`vcsdk sync`, and the standalone fallback paths in
  `V12.Basic`/`V12.Pak` props were repointed. The old
  `V12.Basic/libs/V12.Bindings` location is gone.
- `Finite.V12.All` now references `V12.Bindings` directly, so the metapackage
  really is one reference for everything. `Finite.V12.Pak` already depended on
  `Finite.V12.Bindings`, so `All` consumers were pulling Roslyn in transitively
  either way; the direct reference just makes the promise explicit.
- `ccl bindgen` can now generate facades for real V12 library outputs:
  dependency probing (`--probe`, target dirs, each target's `.deps.json`
  closure into the NuGet cache) fixes the `Origami`/`Serilog` load failures,
  compiler-generated member names (`<Clone>$`) no longer emit unparseable
  source, compiled facade modules keep their method signatures, and
  type-rooted chains like `GameRoot.SelectedWorld.AddElement(...)` resolve.
  `tools/pack-v12-contract-bindings.ps1 -Facades` drives all of this over the
  whole `Finite.V12.All` assembly set (derived from `V12.All.csproj`, so new
  modules flow in automatically) and packs `V12.Facades.coi` next to
  `V12.Bindings.coi`. Installing both makes the `import V12.Core;` /
  `new Element(...)` script style compile — see
  `Docs/CONTRACT_BINDINGS_PACKAGE.md` §2. Contract-side details are in the
  Contract submodule changelog.

### The sedan stops rolling over

- `VehiclePreset.MountY` lets a preset raise the suspension mounts above the
  floor of the chassis box. Because the backend puts a body's inertia at the
  collider centre, that height is the centre-of-gravity knob: ride height, wheel
  hubs, spawn height and the driver seat are all derived from it, so the car
  stays geometrically consistent.
- `Sedan` now uses mounts at `-0.30` instead of `-0.57`, a `1.68` m track
  instead of `1.56`, `AntiRollStiffness` `16000` instead of `9000`, and
  `DamperRate` `5800` instead of `4200`. Mass, springs, steering, drivetrain and
  tyres are unchanged, so weight and turn-in feel identical.
- Measured in `Sedan_FullLockAndFlicks_DoNotRollItOver`: the old preset rolled
  onto its roof from 30 km/h upward on full lock, and on every steering flick.
  The new one leans 3-4 degrees and stays on its wheels at 30, 50 and 80 km/h,
  including side-to-side flicks. The centre-of-mass ratio that tips a car is now
  0.86 g (was 0.65 g), so the tyres slip before the car trips.
- `V12-Packs/AcmeVehicles/prefabs/acme.sedan.xml` re-baked with the new geometry.

### Seat entry: aim at the car, and one game-wide action name

- `VehicleSeatController` (in `V12.Vehicle`) gains `RequireAim` and `AimRange`.
  With `RequireAim="True"` a press only enters a seat on the carrier the player
  is aiming at, using `ToolAim.PlayerAim` (hand in XR, camera on desktop), so a
  bench behind the player no longer wins over the car under the crosshair.
  Leaving a seat never needs aim, because the aim ray starts inside the chassis.
- New `ActionName` property binds a logical input action next to `SeatKey`, so a
  host or the game's own action system drives seat entry by name (for example
  `"interact"`) instead of a private key. Both sources feed one `InputActionMap`
  action, so changing the game binding retargets every seat in every scene.
- `TryGetNearestSeat` honours the aim gate too, so a prompt or HUD shows the same
  seat a press would take.
- `Docs/worldml.xsd` regenerated: `VehicleSeatController` was missing from the
  schema, and the new attributes are authorable in WorldML.

### Voxel streaming: nearest-first fill stops the player falling through the planet

- `VoxelPlanetComponent`'s initial fill used to enqueue every coarse LOD chunk
  before any level-0 chunk (priority `-Level`). On the shipped 500 m sample that
  put 400+ coarse chunks ahead of the ground under the player, so the character
  reached the surface before its level-0 collider existed and fell through the
  planet. A low host frame rate widened the window, because chunk dispatch only
  happens on fixed ticks.
- The create queue is now ordered by distance to the viewpoint for the initial
  fill too (coarse chunks keep only a small tie-break), so the chunk under the
  viewer is meshed and collidable first and the coarse silhouette fills in
  behind it. The `_firstFill` flag is gone.
- `VoxelCollisionTests.Player_Lands_WhenTheHostDropsFrames` reproduces the bug
  end to end: it pumps the sample-scale planet with 0.5 s and 1 s host frames
  (`GameRoot.Update`) and asserts the character lands, stays above the surface and
  is grounded. Before the fix the 0.5 s run already left the character at
  y=443.9, and a 60 Hz control ended at y=-221.

### Vehicles keep their own level-0 terrain (focus anchors)

- New engine contract `ILodFocusAnchor` in
  `V12.Core.Core.Interfaces`. A voxel planet unions every active anchor in its
  world into LOD selection as an extra detail point, streams their chunks at
  their own distance, and `VoxelColliderComponent` builds static bodies around
  them. The contract lives in the engine, so `V12.Voxel` still has no gameplay
  reference and `V12.Vehicle` has no voxel reference.
- `VehicleComponent` implements the anchor, so every car keeps a tight level-0
  ring and colliders under itself even when the camera is a spectator, a
  free-fly observer or another player. `LodFocusRadius` overrides the radius in
  metres; zero uses the planet's `AnchorDetailDistance` default (two chunk
  sizes). `AutoFocusAnchors`, `MaxFocusAnchors` and `AnchorScanInterval` bound
  the scan.
- New `VoxelFocusAnchorComponent` in `V12.Voxel`: attach it to any element (an AI
  car, a rolling prop, a remote player) to get the same ring with no code. It is
  the WorldML-authorable form of the engine contract.
- `VoxelLodSelection.Select` gained an overload taking `VoxelLodFocus` points.
  The traversal stays a single mutually exclusive octree, so a focus cannot stack
  an L0 chunk on a coarse parent the main view already selected.
- Covered by the new `V12.Voxel.Tests` checks (an extra focus gets a level-0
  ring, the main view keeps its detail, leaves stay disjoint and bounded),
  `VoxelCollisionTests.Planet_KeepsDetailAndColliders_UnderAFocusAnchor` (a body
  over an anchor stands on a planet whose camera is 150 m away),
  `VoxelCollisionTests.FocusAnchorComponent_IsAuthorableInWorldML` and
  `VehicleTests.Vehicle_IsALodFocusAnchorOnItsChassis`.
- Documented in `Docs/LOD_FOCUS_ANCHORS.md` (who needs an anchor, WorldML and
  code examples, collision, tuning, multiplayer, debugging), with summaries in
  `VOXEL.md`, `VEHICLE.md`, `V12.Voxel/README.md` and
  `V12.Voxel.Physics/README.md`.

### Tooling: no machine-specific paths in scripts, presets or docs

- Removed every hard-coded local path (drive-letter checkouts, a Desktop Godot
  install, a fixed releases folder and Blender files on a local drive) from the
  launch/pack scripts, the NovaV2 Godot export presets, the avatar Blender
  tools and the docs. Scripts now resolve Godot from `GODOT_EXE`/`GODOT` or
  `PATH`, the releases root from `V12_RELEASES` or `<repo>\releases`, the legacy
  package mirror from `V12_LEGACY_PACKAGES` (off by default), and the editor
  checkout from `V12STUDIO_EDITOR_ROOT` or the sibling layout.
  `pack-editor-android.ps1` defaults its pak/APK/Godot inputs the same way.
- `NovaV2.Host` no longer carries a machine-specific purr feed in
  `nuget.config`; the feed comes from `RestoreAdditionalProjectSources` in the
  csproj through the portable `$(PurrHome)/packages` (run `vcsdk sync` first).
- Doc and sample commands now use repo-relative paths or `<path-to-...>`
  placeholders instead of absolute example paths.

### Managed C# audio: procedural sources, reusable effect chains and bus chains

- New `ManagedAudioSystem` game service (`V12-Engine/Core/Audio`) runs a C# DSP
  graph next to the native audio engine. Managed sources render on a pump
  thread, get a per-source chain, are summed into managed bus stems, and are
  written into one native `AudioChannelKind.Stream` channel per bus. Native bus
  gain, mute, solo and the master still apply, so the Rust core is unchanged.
- New managed contracts in `V12.Audio`: `IManagedAudioSource`, `IManagedEffect`,
  `IManagedAudioEffectControl`, `ManagedEffectChainRuntime` (ordered slots with
  bypass and dry/wet), `ManagedAudioEffectRegistry`, `[ManagedAudioEffect("id")]`
  discovery, and built-in effects `gain`, `tremolo`, `lowpass`, `delay` and
  `reverb`.
- New components: `ManagedAudioSourceComponent` (authoring base),
  `ManagedOscillatorComponent` (concrete demo source), and
  `ManagedAudioEffectComponent` / `ManagedAudioEffectChainComponent` for
  element-hierarchy chains. A chain on a source gets fresh state per source; a
  chain with `Target = Bus` is one shared instance for every managed source on
  that bus. Nested chain elements compose recursively.
- The Studio mixer shows managed sources as normal strips with live C# meters,
  prefixes managed effect chips with `C#`, and marks a managed bus group with
  `C# FX n`.
- `WorldMLSerializer` now writes scalar `List<T>` properties as a
  comma-separated block, so managed effect parameter names and values survive
  save/load and template placement. `WorldMLParser` already read that form.
- Documented in `Docs/MANAGED_AUDIO.md`, with component entries in
  `COMPONENT_REFERENCE.md`.
- Boundary: native `AudioSourceComponent` file clips are still native and are
  not decoded into the managed graph, and managed sources are non-spatial. Both
  are listed as next steps in the managed audio doc.
- Covered by `ManagedAudioTests`: registration and parameter schemas, chain
  order/bypass/mix, oscillator transport, an end-to-end render through a C#
  reverb onto the SFX bus, and a WorldML round-trip.

### Prefab packs: the sedan is now a prefab, and the first pack folder exists

- New `tools/PrefabBaker`: bakes a code-built object into a WorldML prefab.
  `--recipe sedan` (also `sport`, `drift`, `buggy`, `kart`, `van`) spawns the
  preset through `VehicleBuilder`, removes the runtime companions that
  `VehicleComponent.OnAttach` adds, clears uids and writes
  `<World name="acme.sedan">` with the chassis at the origin. Re-run it after a
  `VehiclePreset` or builder change instead of hand-editing the prefab.
- New `V12-Packs/AcmeVehicles`: the first pack folder. `pack.json` carries the
  id, version, prefab metadata and required modules; `prefabs/acme.sedan.xml` is
  the baked sedan (15 elements, four wheels, driver seat, lights, collider and
  dynamic body).
- Covered by `PrefabBakeTests`: the prefab parses back with four wheels and a
  driver seat, `VehicleComponent.OnAttach` restores the authority and visual
  companions that were deliberately not baked, and the child `<Instance>` shape
  plus the editor's root `<Instance>` shape both instance it as independent
  elements.
- The editor pack import is the next slice. Until it lands, install the pack by
  copying `prefabs/acme.sedan.xml` into a project's `scenes/templates/`, then
  drag it in from the Project browser.

### Seat entry is now a reusable vehicle component

- New `V12.Vehicle.VehicleSeatController`: the nearest-seat enter/leave behavior
  that used to live inside `VehicleDemoController`, now a package component with
  `Reach`, `SeatKey` (default `F`), `SeatButton` (default pad `Y`),
  `RequireVehicle` and `AutoExitOnDetach`.
- The component resolves its rig from its own element, a
  `PlayerViewRigComponent`, or a `PlayerBody` child, so it can sit on the view
  element or on the body element. It searches the owning world for unoccupied
  `SeatComponent`s, so a code-built car, a WorldML car and a bench share one path.
- `Current`, `CurrentVehicle`, `IsSeated`, `SeatEntered` and `SeatExited` are for
  HUDs and game rules; `TryEnter`, `TryEnterNearest`, `ExitCurrent` and
  `TryGetNearestSeat` are the code path with no input service.
- `VehicleDemo` uses it and keeps only the reset key, HUD and palette in its
  controller. F enters the nearest car and leaves it exactly as before.
- Covered by `VehicleTests.SeatController_EntersAndLeavesTheNearestSeat`, which
  spawns a sedan, seats a bare player rig, and asserts the seat, the driver gate
  and the exit all follow.

### Voxel LOD follows the player when there is no camera (XR)

- `VoxelPlanetComponent` no longer needs a current `CameraComponent` to know
  where the viewer stands. `UpdateViewpoint` falls back to the local player: the
  tracked XR head first, then the XR rig root (`XRRootComponent`), then a locally
  controlled `IPlayerControlComponent`, then the element named `Player`. The
  planet's own subtree is skipped, so the fallback never walks thousands of chunk
  elements.
- This is what fixes XR on a voxel planet. `PlayerViewRigComponent` clears
  `IsCurrent` on the desktop camera while a headset owns the view, and the host's
  XR camera is a renderer node (`XRCamera3D`), not a `CameraComponent`. The planet
  therefore found no current camera and kept its startup shell as the viewpoint:
  LOD stayed at the coarse ring around the player and `VoxelColliderComponent`
  never built the chunks under their feet, so the player fell through terrain
  that was still rendering. Desktop was unaffected because its camera stays
  current.
- The lookup walks `World.Root` instead of `Element.GetRoot()`, because elements
  added through `World.AddElement` are not linked by `Parent` (so `GetRoot()`
  returns the element itself). Parsed WorldML scenes and code-built scenes both
  resolve now. `FindCurrentCamera` had the same bug: a camera in a code-built
  world was invisible to the planet, so it streamed around whatever viewpoint it
  had first seen. Both searches now agree.
- Also covers a desktop scene whose camera is added or marked current after the
  planet's first update, which used to leave the viewpoint on the shell.
- Covered by `VoxelCollisionTests.Planet_FollowsThePlayer_WhenNoCameraIsCurrent`:
  an XR player tree with no camera at all streams chunks and colliders around the
  player and keeps `Viewpoint` next to them, and by
  `Planet_FollowsTheCurrentCamera_BeforeThePlayer`, which pins the camera as the
  first choice so the fallback cannot hijack a normal scene.

### One aim ray, and a desktop tool demo

- Aiming is now part of the player tree instead of a legacy controller method.
  `ToolAim` gained `PlayerAim(player, xr)` and `AimPose` (source, origin,
  direction, rotation), and `PlayerViewRigComponent` gained
  `TryGetAimRay(origin, direction, source)`. Desktop resolves the camera child,
  XR the tracked right hand, and the player's own forward when neither exists.
  Camera and hand searches check the player subtree before the scene root, so a
  spectator or another player's camera cannot steal the ray.
- Every aim consumer casts with the player's own body excluded
  (`Raycast(ray, ignore, ...)`), because the desktop camera sits inside the
  capsule and the first hit was otherwise always the player. `ButtonSystem`,
  `PickupSystem`, `LaserComponent` and `GrabberComponent` all do this now; the
  laser and grabber used to retry from a point 0.6 m further along instead,
  which could skip a target close to the player.
- `PickupSystem` and `ButtonSystem` no longer require `PlayerComponent`. They
  find the player by `PlayerRigComponent`, aim through `ToolAim`, and the XR grab
  path attaches to the hand the aim returned instead of scanning for
  `VRPlayerComponent` and a child named `XR_RightHand`. Button pressing now works
  in XR for free, and grabbing works on a nested player tree.
- `ToolAim` is public, so gameplay can share the engine's aim instead of writing
  a fourth ray. `GrabberComponent` and `LaserComponent` keep using it unchanged.
- New `V12-Samples/ToolTest`: a desktop scene for the tool stack (player tree,
  laser, `world-editor`, three raycast buttons, static targets). `1`..`8` switch
  editor mode, left mouse is the tool primary, `E` undo, `R` presses a button,
  `F` toggles the beam, and the HUD reports the mode and last action. A test
  instantiates the scene, ticks it, and asserts the tool factory built the
  editor, the laser has an origin, and the player landed on the floor.

### The player tree, and nested players

- A player is now one authored element tree: the element that owns the physics
  body also carries `PlayerRigComponent` and `PlayerViewRigComponent`, and the
  camera, XR origin, hands and capsule visual are its children. The view rig
  gained `ChildrenFollow`, which places the camera at `EyeHeight - FloorOffset`
  and the XR origin at `-FloorOffset` relative to the body instead of moving a
  separate floor element. The old sibling layout still works; it is marked
  `// TODO: remove this` in the source.
- Physics is now parent-aware. `PhysicsLocomotionSystem` creates bodies at the
  element's world pose and writes the simulated pose back as the element's
  parent-local pose, for the dynamic, character, kinematic/static and socket
  paths. A player can therefore live under a planet group, a room, or a moving
  platform; the rig's spawn seed, `Teleport` and `ResetToSpawn` take and store
  world poses through the same `ElementSpace` helper. The only refused parent is
  one with shear or a mirror, which no local pose can reproduce; that logs once.
- The rig publishes a mode's full orientation to the element (a locked body gets
  it written directly, an unlocked body receives it and the backend syncs the
  element), so presentation children tilt with a spherical surface or a seat
  carrier.
- Planar walk publishes **yaw** to the body element every tick, and the physics
  system no longer overwrites a rig-driven element's rotation from capsule
  contacts. Before this, a tree camera pitched but never turned: only the element
  carries yaw, and in `ChildrenFollow` mode nothing else wrote it.
- XR room-scale travel in the tree is rotated by the body's world orientation
  rather than world yaw, so it follows the local ground plane on a planet.
- `PhysicsPlayground` and the EcoVR scene now author the tree; the migration test
  asserts one `Player` element, `ChildrenFollow`, and camera/XR as children.
- `PlayerMotorComponent` is removed. The rig and view rig are the replacement.
  `PlayerComponent` / `DesktopPlayerComponent` / `VRPlayerComponent` remain for
  the samples that use them (AtmospherePlanets needs its flight mode) and are
  staged for removal once the pickup and button aim ray moves onto the rig.

### Baked planet surfaces for voxel planets

- `V12.Voxel` can build a planet from six imported cube-face radius maps
  (`face0.r32` .. `face5.r32`, float32, baked Z-up) instead of procedural
  noise. `PlanetSdf` reads them through the game's `IAssetResolver` (a folder
  or a `{0}` pattern), validates that they are equal square float maps, builds
  a mip chain, and reports the radius range it actually contains.
- `VoxelPlanetComponent` gained `SurfaceMapPath`, `SurfaceScale` and
  `SurfaceMatchRadius`. Matching is the normal case: it rescales the bake so
  the maps' mean radius equals `Radius`, because a bake arrives in modelling
  units. A missing or malformed map set logs once and leaves the procedural
  planet in place.
- `IPlanetSurface` is the seam: `VoxelField` now samples a surface when one is
  authored, so density, gradient, brushes, collision and raycast are the same
  code with a different height function. `VoxelPlanetSettings.MaxRadius` and
  `MinCrustRadius` follow the maps' real texels, keeping the crust band, LOD
  root and raycast core skip valid for a sculpted planet.
- Coarse LODs sample a mip level sized to their lattice spacing, so a distant
  ring is a smoothed planet rather than an aliased 1024^2 face.

### Spherical-gravity player (gravity-aligned walk)

- `PlayerRigComponent.GravityAligned` makes the player stand on a planet
  instead of on world Y. It selects two new pieces on the existing pipeline
  seams rather than forking the rig:
  - `SphericalWalkMotionMode` (`IPlayerMotionMode`) takes up from the gravity
    field, carries the heading and re-projects it onto the tangent plane each
    tick (so walking over a pole does not snap the basis), turns look around
    the local up, and publishes `PlayerBody.Orientation` so the desktop view
    rig tilts with the surface.
  - `GravityAlignedBodyStep` (`IPlayerBodyStep`) replaces the planar steps'
    three world-Y assumptions: jump is an impulse along up, the velocity it
    shapes is the tangent component (radial motion is no longer cancelled as
    "horizontal"), and a character controller keeps the radial speed the
    backend resolved.
- `GravityUp` is the shared helper. It sums the backend's uniform gravity and
  its point-mass field the same way the integrator does, so a mode and a step
  agree with what actually pulls the body; zero gravity reports world up.
- `FallResetHeight` is ignored while `GravityAligned` is set: the far side of
  a planet is legitimately below any Y floor. `FallResetDistance` (distance
  from spawn, `0` disables) catches a player drifting into space instead, and
  the new `FallReset` switch turns the out-of-bounds reset off entirely in
  both modes without clearing the authored thresholds.
- A mode or body step supplied in code still wins; the flag only fills in the
  defaults.

### `vcsdk new module` scaffolder

- `vcsdk new module --name <name>` scaffolds a module class library
  (`ModuleProjectScaffolder` + `templates/module/` in V12-Sdk): a
  `Finite.V12` reference from the Purr feed, the usual
  `Directory.Build.props` import, and a README with build/install steps.
  The generated module is a working example rather than an empty stub: an
  `IV12Module` that adds a clickable screen-space button
  (`V12.Components.UI.ButtonComponent` on a screen-space `CanvasComponent`)
  to `PersistentWorld` and logs each click, showing the live-`GameRoot`
  pattern (including why the persistent world, not `SelectedWorld`, and why
  the legacy raycast `ButtonComponent` is the wrong type) instead of leaving
  first-time module authors to assemble it from the contract docs.

### Mesh colliders for models

- `MeshShape.Custom` colliders (triangle-mesh bodies, previously only
  reachable through the raw backend contract and voxel terrain) are now a
  model-facing feature. `element.AddMeshCollider()` adds one to a single
  mesh-bearing element; `modelRoot.AddMeshColliders(PhysicsBodyType.Static)`
  walks an imported model tree and gives every mesh part a mesh collider
  plus a body where missing. `ModelImporter` gained an `AddMeshColliders`
  option that authors a `Custom` `ColliderComponent` (sized from the part
  bounds) on every static part at import; in WorldML it persists as
  `Shape="Custom"` on the part element.
- `PhysicsLocomotionSystem` now resolves a mesh collider's source mesh by
  priority (imported `StaticMesh` first, then a custom `MeshComponent`, then
  any other mesh renderable with triangles), poses mesh-collider bodies from
  the element's world transform instead of its local transform, and sizes
  the backend fallback/inertia from the mesh bounds. Model parts nested
  under a moved or scaled root therefore collide where they render; before,
  a collider on a part body was created at the part's local (usually
  identity) transform and snapped back there on the first tick.
- New `PhysicsBodyDesc.MeshScale`: the Bepu backend bakes local scale into
  custom-mesh triangles (zero/unset axis = 1; a mirrored scale flips the
  winding swap back so faces stay outward), and skips out-of-range triangles
  instead of throwing during body creation.
- New `MeshColliderComponent` (PHYSICS > Mesh Collider): a grabbing variant
  that resolves the first mesh with triangles on its element, or first in
  its descendant subtree (`IncludeDescendants`), and builds the body from
  it with no `ColliderComponent` needed. Descendant meshes get the relative
  transform baked into their points. `PhysicsLocomotionSystem` honours it
  ahead of `ColliderComponent` shape; `AddMeshColliderComponent()` is the
  game-code form.

### Host pak resolution

- `V12PakResolver` now searches the directory beside the executable for
  `game.json` (and the executable-name pak) before falling back to an embedded
  `res://` pak. A Godot export reports its data folder as
  `AppContext.BaseDirectory`, so a rebuilt sibling pak beside the game exe was
  ignored and the host kept running the pak embedded in the old export. That is
  the "my world edits never appear" trap: `vcsdk build` updates the sibling pak,
  but the game keeps loading the stale embedded one.

### Camera ownership

- `PlayerComponent` and `PlayerViewRigComponent` no longer create a second
  `IsCurrent` camera when the world already has one. They now check the owning
  world before claiming the view, so a scene or spectator camera is not
  silently replaced and a view with no explicit `CameraId` cannot resolve the
  wrong camera by scene order.
- NovaV2's fallback `GameCamera` is now gated: a world with no camera but a
  player stack (`PlayerComponent`, `PlayerViewRigComponent`,
  `PlayerRigComponent` or `PlayerMotorComponent`) is left alone and logs a
  warning instead of receiving a host camera. The fallback is also marked
  `NonPersistentComponent`, so a host-added camera is never saved into a scene.
- Removed the host-added `AutoMainView` / `AutoMainCanvas`. A
  `RenderViewComponent` alone only names a camera; without a UI surface and rect
  the frame producer emitted no view, the renderer published no viewports and
  the screen showed only the environment sky. Adding the UI surface fixed the
  camera but put a black canvas strip across the top of the screen. The frame
  producer already has a single-camera fallback (first `IsCurrent` camera,
  full viewport) when a world has no authored view, so a host view is not needed:
  the fallback is now the only path, and the top bar is gone. `V12HostOptions.AutoMainView`
  was removed with it.
- `PlayerRigComponent` warns at attach when a physics body is nested under a
  parent with a transform. Physics runs in world space while the rig writes the
  element's local transform, so that layout simulates the body at the origin
  while the view follows the authored offset. Keep `PlayerBody` at the world
  root (`Docs/PLAYER_RIG.md`).
- Added `PlayerComponentFlightTests` coverage for both camera cases: an
  existing current camera wins, and an empty world still gets a current player
  camera. `CameraOwnershipTests` covers the same contract for
  `PlayerViewRigComponent` (yield to a scene camera, claim a free view).

### Procedural locomotion (`V12.Skeletal`)

- Added clip-free biped locomotion: `HumanoidRig` (role map plus reference-pose
  measurements), `ProceduralGait` (distance-driven gait, pelvis solve and
  two-bone legs), `GaitSettings` / `GaitInput`, and
  `SkeletalProceduralLocomotionComponent`. It adapts walking and running to
  measured world speed, so there is no clip to find or author.
- Added ordered pose stages to `SkeletalManagerComponent`:
  `AddPoseStage` / `RemovePoseStage`, `SkeletalPoseStage`
  (`Procedural` / `Ik` / `Final`) and `LastDeltaTime`. Stages run by value, not
  registration order. `SkeletalIKComponent` now registers as `Ik` instead of
  subscribing to `PoseUpdated`, so a procedural body and tracked arms compose
  in a fixed order.
- Added `SkeletalPoseSolver.RotateBone` and `BoneModelMatrix`, plus a
  model-space bone rotation in `SkeletalIk`, so procedural solvers can lean a
  spine or swing a shoulder against the composed pose.
- The gait derives up, left and forward from the rig's bones, not from world
  axes. A rig imported Z-up (a glTF whose axis conversion lands in the root
  element) binds and poses correctly; CesiumMan is the integration check.
- Added `SkeletalGaitTests`: synthetic-biped invariants (distance-driven phase,
  no foot sliding during stance, leg reach, swing lift, flight phase, flat
  soles, idle return, no NaN) plus a CesiumMan bind and walk check.
- Added `V12-Samples/ProceduralCharacter`, a WASD third-person walk/run sample
  with no animation clips.

### Live renderer build logs

- `vcsdk sync` now streams child process output as it arrives instead of
  buffering stdout/stderr until exit, so a long `dotnet publish`, `dotnet pack`
  or Godot export no longer looks hung.
- Renderer builds print the queued plan before the pack phase, then the
  `dotnet publish` command, exit code, staging folder, copy destination,
  `renderer.json` path, the resolved Godot executable and the export path.
  `dotnet publish` now defaults to `minimal` verbosity so restore/build
  progress is visible; `--verbose` still switches it to `normal`.
- Module packing reports `(n/N)` progress.

### Finite name for the bindings package

- Renamed the NuGet package `V12.Bindings` to `Finite.V12.Bindings`, so
  `vcsdk sync` and the Purr feed use the same `Finite.V12.*` prefix as every
  other engine module. The assembly, namespace, project path and Contract
  `.coi` archive stay `V12.Bindings`, so `using V12.Bindings`,
  `--bind V12.Bindings.dll` and `V12.Bindings.Tests` are unchanged.
- `Finite.V12.Pak` now declares the dependency under the new package id, and
  the SDK module list, the pack script and the architecture tables show
  `Finite.V12.Bindings`.

### Windowless host and multiplayer connection tests

- Added `V12.Headless`, a pak host with no window and no `RenderPipeline`. It
  loads content through `V12.Host`, forwards gameplay flags through
  `GameRoot.LaunchArguments`, and runs the same `GameRoot` a graphical renderer
  uses. Options cover `--pak`, `--world`, `--fps`, `--ticks`, `--seconds`,
  `--audio`, `--ui` and `--silent`; `--xr on` is rejected with a clear message
  because a dedicated server has no tracking service or present target.
- Registered `headless` as a renderer in the SDK. `vcsdk sync --build-renderer
  headless` installs it into `~/.purr/renderers/headless/<rid>/`, and
  `vcsdk build -r headless` deploys the renamed host beside the pak, so a
  dedicated server uses the same `-r` path as NovaV2 and Rockstar.
- Added `HeadlessHostTests` for option parsing, pak loading, world selection and
  the unpaced tick limit, plus `HeadlessConnectionTests` and a reusable
  `HeadlessNetworkHarness`. The harness runs one server root with a real
  `NetworkWorldLink` and any number of UDP clients over loopback, with no
  renderer on either side, and covers join ids, late-join snapshots, targeted
  snapshot delivery, delegated-element release on disconnect and server ticks.

### Pen tablets and a WorldML whiteboard

- Added `InputPointerKind` and pressure, tilt, inverted-pen and normalised
  pointer fields to `InputEvent` and `InputSnapshot`. NovaV2 maps Godot's
  `InputEventMouseMotion.Pressure`, `Tilt` and `PenInverted` into the snapshot,
  including button events, so a stylus is a first-class pointer device.
- Added `PenInputComponent`: pressure min/max, exponent, dead zone and
  frame-rate-independent smoothing, plus `IsPen`, `IsInverted`, `TipDown`,
  `BarrelDown`, tilt and normalised pointer readouts. Mouse and touch report
  pressure 1, so existing gameplay keeps working. An inverted pen drives the
  eraser.
- Added the `XRWhiteboard` sample. Its board is a `RenderTextureComponent` on a
  world mesh; `WhiteboardBoardComponent` rasterises strokes into the CPU pixel
  store and `WhiteboardControllerComponent` maps a camera ray (desktop) or the
  right hand (XR) to board UV. Pen pressure changes stroke width and alpha.
- Strokes are saved as `WhiteboardStrokeComponent` elements with compact
  `u,v,pressure` point strings. `F5` writes the `Strokes` subtree as WorldML and
  `F9` replaces it and replays the pixels, so the board is ordinary world data
  and can be hand-edited.
- Added `PenInputTests` and `WhiteboardTests`, including a WorldML save/load
  round trip and the sample scene wiring.

### Clients can see their own body, with a local view override

- Removed the client-side "hide my whole avatar" behaviour from
  `HelloMultiplayer` and `MultiplayerDemo`. A client now renders its own
  replicated body, so looking down shows the avatar it is standing in.
- Added `V12.Components.LocalViewOverrideComponent`. It hides chosen elements
  for the local peer only: `Targets` are always hidden for this viewer,
  `XrTargets` are hidden only while an XR tracking service is registered, and
  `OnlyForLocalOwner` (default on) restricts it to the peer that simulates the
  owner element. `Active` is local presentation state, so other peers keep the
  full element. Targets accept names (`Head`), exact paths (`XRRig/Head`),
  parent paths (`../Avatar_1005/Head`) and world-root paths
  (`/Avatar_1005/Head`), which also covers imported skinned-mesh part elements.
- Both samples put the component on each spawned avatar with
  `Targets = "Head"` and `XrTargets = "LeftHand;RightHand"`. The owning client
  hides the head cube at its first-person camera height and the replicated hands
  while tracked XR hands are drawn; the host and other clients still see them.

### Join snapshots only go to the joining peer

- `NetworkWorldLink.OnClientConnected` was calling a private `SendSnapshot()`
  that sent through `_session.Cables.SendData`, so the host broadcast the full
  world snapshot to **every** connected client whenever anyone joined. Each
  existing client then replaced its whole world mid-session: its own
  `Avatar_<playerId>` was rebuilt as a new element while the bootstrap's
  `_ownAvatar` and `HelloAvatarSyncComponent` still pointed at the detached old
  one. The client's own body reappeared at its camera (blocking the view) and
  stopped following the rig, while other peers saw it frozen at spawn. It only
  looked fine when the same machine hosted and only one client was connected.
- The snapshot now goes through `NetworkHost.SendToClient(joiningPlayerId)`,
  so existing clients receive only the new avatar's `WorldDelta`.
- Both samples keep the `PlayerWelcome` after resolving it and re-bind the owned
  avatar when the live element is replaced. `HelloAvatarSyncComponent.SetAvatar`
  gained a `teleport` flag so a rebind keeps the rig where the player stands;
  `MultiplayerPlayerController.RebindAvatar` keeps prediction and position.
- `NetworkHost.ConnectedPlayerIds` / `NetworkWorldLink.ConnectedPlayers` expose
  the live peer ids. `HelloMultiplayer` and `MultiplayerDemo` reconcile their
  avatar table once per second on the host and remove orphan bodies, so a missed
  `ClientLeft` can no longer leave a ghost that duplicates in later snapshots.
- Player ids stay monotonically increasing and are never recycled: they appear
  in authority grants, voice packets and client commands that can still be in
  flight after a disconnect, so reusing one would let a late packet apply to the
  next peer.

### Multiplayer samples: one `--join` switch, no environment variable

- Added `V12.Core.Networking.MultiplayerLaunchOptions`, the shared parser for the
  host/client switches. `--join <address>[:port]` now takes an inline port
  (`--join 192.168.0.107:7788`), including bracket IPv6 (`[::1]:7788`), so a
  client launch is one switch instead of `V12_MP_HOST` plus `--mode client`.
- `--server` and the run scripts' `--HostAddress` spelling are aliases for
  `--join`. `--mode`, `--port`, `--solo` and `--off` behave as before.
- `--host` now takes the address to listen on: bare `--host` binds every
  interface (`0.0.0.0`, as before), while `--host 192.168.0.107[:7788]` binds
  only that address. `--bind <address>[:port]` is the explicit spelling and
  also hosts on its own. This flips the old "`--host <address>` means join"
  shorthand: use `--join`, or keep `--mode client --host <address>` for the
  old meaning. `NetworkHost` gained a bind-address constructor and
  `ResolveBindAddress`; a specific IPv4 bind disables LiteNetLib's IPv6
  socket so nothing else on the machine answers on the port, and
  `NetworkWorldLink.Host` gained `IPAddress`/`string` bind overloads plus a
  `BindAddress` property. `V12_MP_BIND` is the matching environment fallback.
- `MultiplayerDemo` and `PhysicsPlayground` now read `GameRoot.LaunchArguments`
  like `HelloMultiplayer` already did. Previously only the Hello sample honoured
  the switches; the other two read environment variables only, which is why a
  `--mode client` launch still needed `V12_MP_HOST` set. The `V12_MP_MODE`,
  `V12_MP_HOST`, `V12_MP_BIND` and `V12_MP_PORT` variables stay as fallbacks, and
  a port in the host, bind or join address wins over `--port`.
- Added `MultiplayerLaunchOptionsTests` and updated the three sample READMEs.

### Environment capture follows the rendered world

- `RenderEnvironmentCapture` now reads the `EnvironmentComponent` of the world
  the active scene views render, not just the focused world. Tool hosts keep
  their chrome world focused while the viewport targets the edited scene world,
  so a scene's sky, ambient, shadows and fog were silently ignored in the
  editor (and during Play). Fallback order is view world, focused world,
  persistent shell, so an editor scene with no environment still gets the
  chrome's dark clear.
- `GameRoot`/world states are unchanged: games whose views render their own
  focused world resolve to the same environment as before.
- `NovaV2Renderer` re-claims the viewport `World3D` environment on each frame.
  `NovaV2Runtime` seeds the UI backdrop into that slot at startup (for hosts
  with an `IUiBackdrop`), which detached the renderer's own environment
  resource: every later sky/ambient/fog/shadow value was written to a resource
  the viewport no longer rendered. Scene environments now reach the screen in
  the editor and in any host with a backdrop.

### NovaV2 input and pak module loading

- NovaV2 registers the host input actions on every run, not only when it builds
  the built-in demo world. Packed gamepaks previously received no
  `move_forward` / `move_backward` axes, so the stock `PlayerComponent` could
  not move, and `fly_up` / `fly_down` / `interact` were dead too.
- Host key bindings carry a physical keycode and a logical keycode. Real
  keyboards still bind by position, while synthetic and remote input that only
  reports a keycode now drives the same actions.
- `PlayerComponent` applies `_yaw` to the player element in fly mode. The
  camera carries pitch only, so flying could pitch but never turn left or
  right even when movement input arrived.
- NovaV2 mouse look resolves the local player from the selected world as well
  as the persistent shell world. `GameRoot.Player` only searches
  `PersistentWorld`, so a packed gamepak's player never received
  `AddMouseDelta` and the camera could not rotate.
- `GamepackLoader` and `V12PakLoader` reuse an assembly the host already
  provides instead of warning that an assembly with the same name is already
  loaded. This happens when an optional module is installed in the renderer
  slot and also shipped through `<V12PakExtension>`.
- Added `PlayerComponentFlightTests`: forward input flies toward -Z and mouse
  look yaws the player while flying.

### V12.Voxel: distance LOD, streaming, and collision

- `VoxelChunkKey` now carries an LOD `Level`. Level 0 is the base voxel lattice;
  level *L* samples every `2^L`-th voxel and covers `2^L` times the ground, while
  origins stay on the base lattice so same-level chunks remain crack-free.
- New `VoxelLodSelection` (pure octree over the chunk grid) picks the loaded set
  for a viewpoint. The finest ring is `DetailDistance` at full voxel size, each
  ring outward doubles the spacing, and the coarsest ring always covers the whole
  planet. `MaxLoadedChunks` is a hard cap.
- `VoxelPlanetComponent` streams chunks in and out under a per-tick budget with
  coarsest-first initial fill, nearest-first afterwards. Unloaded chunks release
  their cached density grid. New `DetailDistance`, `ViewDistance`,
  `LodHysteresis`, `MaxLoadedChunks`, `ChunksPerTick`, `SelectionInterval`,
  `AutoViewpoint`, `Focus` and `Skirts` settings, plus `SetViewpoint` for
  servers and scripted scenes.
- `VoxelSurfaceNets` meshes at the key's LOD spacing and generates border skirts
  for chunks that meet a coarser ring. The base noise is band-limited per level
  (`VoxelField.SampleBase(p, sampleSpacing)`), so distant rings do not alias.
- `VoxelTerrain.Raycast` skips the solid core in one step and marches only the
  crust shells. Edits inside the ray disable the skip, so carved tunnels still
  pick. `Apply` now records `EditMin`/`EditMax` and updates cached grids at every
  loaded LOD.
- New chunk lifecycle events on the component (`ChunkLoaded`, `ChunkRebuilt`,
  `ChunkUnloaded`), `TryGetChunk`, `GetLoadedChunkKeys`, `SelectedChunkCount`,
  `PendingChunkCount` and `LastStreamMilliseconds` for diagnostics and adapters.
- **Sector merging.** Chunks are grouped per LOD level (`VoxelSectorKey`) and
  concatenated into one `VoxelSectorMesh`, which is the draw item. Chunk elements
  stay as inactive data holders so the collision adapter can still read their
  arrays; capture skips them. The shipped 500 m sample goes from 768 chunks to
  40 draw items. `SectorMerging`, `SectorChunks` and `SectorsPerTick` are
  component settings.
- **Threaded meshing.** `VoxelAsyncMesher` runs surface-nets and sector merges on
  the thread pool. The game thread snapshots a chunk's density grid (or the
  sector's chunk mesh references) and installs finished arrays; no ECS or
  renderer state is touched off-thread. A per-chunk edit version discards a job
  that sampled before a brush. `ThreadedMeshing` and `MesherThreads` control it;
  setting `ThreadedMeshing = false` restores the synchronous path.
- New optional package **`V12.Voxel.Physics`** (`Finite.V12.Voxel.Physics`):
  `VoxelColliderComponent` gives level-0 chunks inside `CollisionRadius` static
  `MeshShape.Custom` bodies through the engine `IPhysicsBackend` contract. It
  references only `V12.Voxel` and `V12-Engine`, so `V12.Voxel` stays physics-free.
- **`V12.Physics` custom meshes now convert winding.** Bepu meshes are one-sided
  and take the opposite winding from the engine's documented counter-clockwise
  render convention. `BepuShapeFactory` swaps the second and third index so a
  mesh that renders front-facing also collides and raycasts from that side.
  Previously every `MeshShape.Custom` collider faced inward: rays passed through
  the visible surface and only hit it from inside the geometry.
- `V12.Architecture.Tests/VoxelCollisionTests` proves the whole stack end to end:
  a voxel chunk mesh is raycastable from outside, and a Bepu character body under
  point gravity falls onto streamed terrain and stays grounded.
- `V12-Samples/VoxelPlanet` is now a walkable 500 m planet: point-mass gravity,
  a character body, terrain collision, a spherical first-person controller and
  the terrain tool. The sample registers `BasicRegistry` and clears uniform
  gravity. It ships a 44,104-chunk full-resolution surface, keeps ~768 chunks
  loaded and merges them into 40 sector draw items.
- `V12.Voxel.Tests` now covers level-2 seam watertightness, LOD selection bounds
  and coverage, skirt geometry, shell-skipping raycasts, coarse-cache edit
  propagation, sector merge concatenation, the shipped sample-scale selection,
  and a headless asynchronous component stream with sector merging.
- `V12.Architecture.Tests` gains boundary checks for the new package. Docs:
  `docs/VOXEL.md`, `V12.Voxel/README.md`, `V12.Voxel.Physics/README.md` and the
  sample README describe the LOD, streaming, sector merging, threaded meshing and
  collision design.

### V12.Atmosphere: clients, insulation and package docs

- The environment service now scans **loaded** worlds, not just the simulated
  set. A client's remote game world (and a paused preview world) is sampled
  correctly; `Sample(point)` previously returned the fallback air for a client
  world because `WorldAuthority.Remote` sets `Simulated = false`.
- `EnvironmentProbeComponent` runs on every peer
  (`ComponentSimulationScope.Everywhere`), so a client HUD samples the world it
  renders even when the player body is host-simulated.
- Mutable compartment and volume state is marked `[Sync]`: pressure, oxygen,
  temperature, leak rates, priority, enable state and runtime-driven volume
  fields replicate instead of living only on the simulating peer.
- A sealed compartment is now insulated by default
  (`TemperatureLeakRate = 0`). `Seal()` closes gas and temperature exchange;
  `OpenLeak(rate, temperatureRate)` derives a slower temperature rate for a
  breach unless one is passed. New `Heat()` / `Cool()` hooks let a heater or
  life-support script warm or cool a room.
- `VolumeM3` now actually scales the gas leak rate, against a 30 m³ reference.
- Region composition is layered: a volume edge blends into the next lower region
  (a pool inside a room blends into the room, not the bare planet).
  `SampleExcept(point, region)` lets a compartment equalise with its
  surroundings, so a submarine leaks toward water rather than planet air.
- `Sample`/`SampleOutside` rebuild the cache when an element add/remove is
  pending, and `Initialize` no longer caches an empty world set before gamepaks
  load. Components no longer call `Ensure()` from `OnAttach`, so building a
  world before a `GameRoot` exists does not throw.
- Fixed `EnvironmentProfileComponent.SampleHere()` always sampling altitude 0;
  added `SampleAt(point)`. Fixed the `SoundSpeed` and `Wind` documentation to
  match the implementation. `BlendDistance` is clamped to the volume's
  half-thickness so a large soft edge cannot leave the centre part-blended.
- `EnvironmentProfile.SampleAtAltitude` now eases the temperature from the
  tropopause clamp (-90 C) to the -270 C vacuum baseline over four scale
  heights above the vacuum threshold. The first vacuum sample previously
  snapped straight from -90 C to -270 C at the edge of the atmosphere.
- Packaging/docs: `tools/pack-purr.ps1` now packs `Finite.V12.Atmosphere`, the
  `V12.All` description lists it, and the package README documents the renderer
  slot / `V12PakExtension` / WorldML pin requirements. New tests cover remote
  worlds, probe scope, volume-scaled leaks, sealed temperature, submerged
  compartments and layered volume edges.

### V12.Voxel planet generator docs

- Added `V12.Voxel/README.md`, a full guide to the voxel planet generator:
  settings, `VoxelPlanetComponent`, `VoxelTerrain`, chunking, surface-nets
  meshing, brushes, raycasts, strata colour, persistence and limits. The package
  now packs the README, and `NoiseOctaves` is exposed on the component and
  inspector to match `VoxelPlanetSettings`.

### Atmosphere Planets sample

- New `V12-Samples/AtmospherePlanets` demo: a 12,000 km-circumference
  Earth-like homeworld and a 600 km moon/Mars analogue, both with
  `EnvironmentProfileComponent`s and one player `EnvironmentProbeComponent`.
- The stock `PlayerComponent` flies the camera; a sample
  `AtmosphereFlyController` adds mouse capture, scroll-wheel speed control,
  shift boost and the HUD readout.
- Optional volumetric fog is driven from the live atmosphere sample: dense blue
  haze in breathable air, faint ochre haze in thin Mars air, off in vacuum.
  `R` toggles volumetric fog at runtime.
- The camera now clips 10 m to 12,000 km instead of 1 m to 100,000 km. The old
  ratio broke Godot's float32 projection: `far - near` rounded back to `far`,
  the far plane collapsed to a zero normal, and the renderer logged
  `create_frustum_points` errors every frame. The new ratio (1.2e6) still covers
  both bodies. The limit is documented on `CameraComponent` in
  `COMPONENT_REFERENCE.md`.
- The space backdrop is now the SpaceFlight nebula panorama
  (`Assets/skybox_space.jpg`), so vacuum shows a star field instead of the solid
  near-black fallback.
- Terra and Cinder use the SpaceFlight Earth and Mars day maps as material
  textures. `PlanetSphereMesh.UseVertexColors` opts out of the procedural
  palette when a scene supplies a texture, so the map is not tinted by the
  fallback colours. Terra's map is offset half a turn (`Uv1OffsetX=0.5`) so the
  opening view lands on the Pacific/Americas rather than the brown Asia/Africa
  cap.
- A neutral `CameraKey` directional light is parented to the player camera, so
  the face you look at is always lit; the warm sun and cool fill remain fixed.
- Volumetric fog is now off by default and uses a lighter density/length when
  `R` enables it, so the planet day maps are not washed into a flat cyan fog.
- Mouse-wheel flight speed doubles per notch, so a few notches move from 2,000
  m/s into the hundreds of thousands.
- Added an architecture test that parses the sample scene and verifies both
  profiles, the player rig, the planet meshes and a breathable homeworld
  sample. The environment service now notices a newly opened world even when a
  probe built the cache during world parsing.

### Render textures

- New user-owned render textures (`RENDER_TEXTURES.md`): named CPU-writable
  pixel arrays at arbitrary size/format with dirty-region uploads, an
  optional `IPartialTextureUpload` renderer contract (NovaV2 and Rockstar
  implement it), camera-target mode bound from `RenderViewComponent`
  (`RenderTextureName`), material sampling via
  `v12://RenderTextures/<name>`, and a `RenderTextureComponent` for authoring.

### Pak packing skips tooling folders

- `V12PakBuilder` no longer packs `.vs`, `.git`, `bin` or `obj` segments or a
  root `build/` folder. Raw-tree packs previously failed with Visual Studio
  open (locked `.vs/<solution>/FileContentIndex/*.vsidx`) and bloated archives
  with build output.

### `PlayerComponent` / `GrabSphereComponent` no longer duplicate on parse

- Both create a named child in `OnAttach` (`PlayerCamera3D` / `GrabSlot`).
  Because the WorldML parser attaches components before parsing nested
  elements, the authored child arrived afterwards and stacked beside the
  created one on every load/round-trip. They now adopt the authored child on
  arrival (and drop further duplicates), so pre-stacked scenes self-heal to
  one camera/slot on load.

### Editor: separate game view, scene-only gizmo, drag-and-drop, templates

- The Game view always renders through the scene's camera on its own pass
  (edit mode included); the transform gizmo is restricted to the Scene view
  via `RenderFilterComponent.ViewId` and sized to the editor camera.
- Model and template tiles drag into the viewport (or click-tile-then-click
  carry mode), landing resting on the ground at the drop point by bounds.
- Templates are created from the hierarchy footer or Element menu and placed
  from the Element menu, the project browser, or by dragging; saving is
  blocked during play mode.

### `vcsdk sync` can build renderer slots

- `vcsdk sync --build-renderer <id>[,<id>]` now optionally builds renderer
  hosts into `~/.purr/renderers/<id>/<rid>` after the package pack, stamped
  with the same version, so a first sync or an update on a new machine lands
  working renderer slots instead of only a NuGet feed. The flag is repeatable
  or comma-separated, may be given bare (or as `all`) to build every known
  renderer (`novav2` - alias `nova` - and `rockstar`; the discontinued
  MonoGame/Pulsar host is not offered), and also accepts `-r`/`--renderer`.
- `--rid <rid>` (alias `--runtime`) selects the target RIDs, comma-separated
  or repeated, defaulting to the host RID. `mac-*`/`macos-*` spellings are
  normalized to `osx-*`. `--configuration Debug|Release` picks the build
  configuration (default Release; Godot `export-debug`/`export-release`) and
  `--godot <exe>` overrides Godot discovery (`$GODOT`, then
  `godot`/`godot_mono` on PATH).
- MonoGame/Rockstar are built with the same single-file self-contained
  `dotnet publish` as `tools/build-renderers.ps1`; NovaV2 is exported headless
  with the preset matching each RID in `NovaV2.Host/export_presets.cfg`
  (parsed at sync time, so a newly added macOS preset becomes buildable with
  no SDK change; RIDs without a preset error before packing, listing the
  available ones). NovaV2 exports get the missing `Finite.V12.*` assemblies
  filled in from the just-packed feed and verified present, replacing the
  `install-novav2-renderer.ps1` + `install-v12-packages.ps1` +
  `check-v12-deps.ps1` sequence for the common case. `--list` prints the
  resolved plan without building; `--force` continues past a failed renderer
  but sync still exits nonzero.

### Tracy coverage across packages, and `vcsdk sync --tracy`

- Added Tracy zones (and plots where counts matter) to the packages that had
  none: `Vehicle.Step` (+ grounded-wheels plot), `Voxel.Chunk.Build`
  (+ Voxel Vertices/Triangles plots) and `Voxel.Brush.Apply`,
  `Gravity.Orbital.Propagate`/`PropagateNumerically`, `Skeletal.Pose.Compose`,
  `Skeletal.Ik.*`, `Skeletal.Model.Build`, `Pak.Load`/`LoadFromStream`/`Build`,
  `Host.Start`/`Host.LoadPak`, `Paper.PrepareWorldCanvases`/`StepWorldCanvases`,
  `Runtime.FrameHost.Render` with `CaptureUi`/`CaptureFrame`/`Build`/`Submit`
  sub-zones, `Runtime.Svg.Rasterize`, `WorldML.Parse`, per-system
  `Basic.<System>.Update` zones (Locomotion, Buttons, Camera, Pickup, Network,
  RemotePlayers, Scripts, WorldSync), `Editor.Viewport.Tick`,
  `Editor.Gizmo.Build`, `Editor.Controller.Update`, `NovaV2.Host.Process`,
  `NovaV2Renderer.Submit`/`ApplyFrame`, `NovaV2.Texture.Load`, and the Rockstar
  mirrors (`Rockstar.Tick`, `Rockstar.Input.Poll`, `RockstarRenderer.Submit`).
  `GravityField.SampleAcceleration` is deliberately not zoned (per-body call;
  the physics gravity snapshot already times the loop).
- `V12.Audio` and `V12.Voice` sit below the engine and cannot reference
  `V12Profiler`, so each gained a small internal `V12Trace` shim (same cached
  source-location pattern) used by `Audio.EffectChain.Process` and the voice
  codec/jitter-buffer zones (`Voice.Codec.*`, `Voice.Jitter.*` + jitter-depth
  plot). Tracy-CSharp is a conditional package reference (`V12Tracy=true`)
  in both, so non-Tracy builds are unchanged.
- New Editor/Pak/Audio bands in `V12Profiler.Colors`.
- `vcsdk sync --tracy` packs (and builds renderers) with `-p:V12Tracy=true`
  on every dotnet pack/publish; the root `Directory.Build.props` turns that
  property into the `TRACY` define for every chained project (preserving the
  default `TRACE;DEBUG`). `--property <name=value>` (repeatable) passes
  arbitrary MSBuild properties through the same pipeline. For NovaV2 exports
  the properties are handed to Godot's C# build through the environment,
  which MSBuild imports as properties. `tools/pack-purr.ps1` now uses
  `-p:V12Tracy=true` for both its build and pack steps instead of overriding
  `DefineConstants` outright.

### UI rebuild coalescing (producer memo + FrameHost throttle)

- `PaperUiDrawBuilder.Append` memoizes its last result keyed by `PaperFrame`
  identity (Paper allocates a fresh frame per layout, so identity means
  unchanged UI): repeat appends re-add the cached view/items and touch their
  handles instead of re-hashing every mesh on every submitted frame. A large
  static HUD no longer costs O(UI) per frame whenever the 3D scene is dirty.
- `FrameHostOptions.UiRebuildMinIntervalSeconds` caps how often Paper
  re-lays out; between captures the last layout is reused and the UI-dirty
  flag is peeked (new `GameRoot.UiDirty` / `HostRuntime.UiDirty`) rather than
  consumed, so simulation continues at full rate while heavy UI rebuilds are
  coalesced. `ForceFrame` bypasses the interval.
- `FrameHost.IsUiReady` flips once a frame with non-empty screen UI has been
  submitted; hosts can keep a loading screen up until then.

### SVG rasterization for non-Godot hosts

- Added `V12.Runtime.SvgRasterizer`, a backend-free managed SVG rasterizer
  (path flattening plus a supersampled scanline fill/stroke pass honouring
  `fill-rule`, `clipPath`, transforms and inherited paint). It returns the
  same tightly packed RGBA8 `TextureData` NovaV2's Godot loader produces.
- Rockstar now routes `.svg` textures through it: untinted loads rasterize
  directly, and tinted loads use a cached white mask recoloured per tint,
  mirroring `GodotTextureLoader`. Previously the Raylib/stb_image decoder
  rejected SVG outright, so every SVG icon (including the editor's) rendered
  blank under Rockstar.
- Rockstar also supplies `SvgRasterizer` to `FrameHostOptions`, so inline
  `SvgComponent` sprites rasterize instead of drawing the placeholder quad.
  NovaV2 keeps its Godot/nanosvg rasterizer.
- Fixed Rockstar's in-memory image decode passing the bare extension
  (`"png"`) to `LoadImageFromMemory`, which Raylib rejects; it now passes
  the dotted form (`".png"`), so PNG textures loaded from pak assets decode
  again (e.g. the editor viewport grid).

### World saves, UID identity and the frame-host boundary

- Added `.v12save` world persistence in `V12-Engine/Core/Persistence/`:
  - `GameRoot.SaveWorld` / `LoadWorld` / `CaptureWorldState` /
    `RestoreWorldState`; `WorldState` is the reconstructable snapshot.
  - Element identity is the UID. Saving pins UIDs onto unpinned elements by
    default; loading always assigns fresh element/component ids. Legacy `long`
    element references in `RenderViewComponent`, `RenderFilterComponent` and
    `ViewportComponent` remap through `IRemapElementIds`, and
    `RenderViewComponent` remaps its `WorldId` through `IRemapWorldIds`.
  - Components opt into extra runtime state with `IComponentSaveState`;
    `PhysicsBodyComponent` now persists linear/angular velocity that would
    otherwise be lost because it is `[BsonIgnore]`.
  - The file is `V12S` magic + schema version + Brotli-compressed BSON, written
    atomically, with size/element/depth limits.
  - Restoring into a loaded world replaces it in place, detaches the old tree,
    tracks the new one and preserves local-only (`NonPersistentComponent`)
    root subtrees.
- Added `V12.Runtime.FrameHost` and `FrameHostOptions`. NovaV2 and Rockstar now
  share the same dirty/environment/UI/producer/submit loop instead of each
  maintaining their own copy; `SceneBootstrap.EnsureDefaultCamera` replaces the
  duplicated default-camera code.
- Renderer boundary cleanup:
  - `IRenderFramePipeline.Render` takes only `float deltaTime`; host capture is
    provided through the new `IRenderFrameSource` interface instead of passing
    `GameRoot`.
  - `V12.Rendering.IRenderAssetSource` lets a backend resolve/read assets
    without `GameRoot.Instance` or the service registry. NovaV2 and Rockstar
    texture loaders now take it; `GameRootAssetSource` is the host adapter.
  - `RenderFrameProducer` reads `RendererCapabilities` and degrades explicitly:
    unsupported skeletons draw the bind pose, particles are skipped, shadows are
    disabled, with one warning per feature.
  - The renderer scaffolder now teaches a host-side `FrameHost` instead of a
    renderer-side `GameRoot` pipeline.
- `V12HostOptions.StartGamepaks` lets a shell own gamepak selection; Rockstar now
  uses `V12Host` for pak discovery/loading (`game.json`, split parts, dev inbox,
  diagnostics) instead of hand-rolling it.

### Sprites and SVG as render-frame draw items

- `RenderFrameProducer` now converts `SnapshotNodeType.Sprite` and `Svg`
  snapshots into ordinary unlit textured quads. They flow through the normal
  mesh/material path, so both NovaV2 and Rockstar draw them without
  sprite-specific renderer APIs.
- Added an optional `svgRasterizer` hook to the producer. NovaV2 supplies a
  Godot-backed inline SVG rasterizer; a host without one still gets a tinted
  quad placeholder.
- Sprite/SVG meshes and materials are cached by element/version, so a static
  sprite does not rebuild its quad or texture every frame.
- Added `WorldBillboardMode` to sprite/SVG rendering. Both backends map the
  material billboard flag to their native implementation (Godot billboard
  material, R3D billboard mode).
- Added producer coverage for sprite and SVG draw-item emission.

### Global fog and volumetric fog authoring

- Added depth-fog and volumetric-fog fields to `EnvironmentComponent`
  (`FogMode`, color, start/end, density, sky affect, and the
  `VolumetricFog*` settings), with inspector sections.
- Added `V12.Runtime.RenderEnvironmentCapture`, one shared capture for sky,
  ambient, shadows, fog and volumetric fog. NovaV2 and Rockstar now use it, so
  both backends see the same authored environment.
- NovaV2 maps the volumetric color to Godot's `VolumetricFogAlbedo`; Rockstar
  maps the same data into R3D's scattering/absorption settings. The built-in
  Rockstar demo enables a light volumetric fog.
- `FogComponent` remains local-volume authoring data for now; the renderer frame
  contract carries the global `EnvironmentData.Fog` settings.

### Rockstar push-renderer migration

- Ported `Rockstar/R3DRenderer` from the legacy packet feed to
  `V12.Rendering.IRenderer` (`Submit(RenderFrameLease)`), including resource
  handles, device epochs, frame validation, views, draw items, lights,
  environment and render targets.
- Added `RockstarRuntime`, which drives `GameRoot.V12Tick`, forwards Raylib input
  through `InputService`, and builds frames with `RenderFrameProducer`. Rockstar
  now hosts Paper through `V12.Runtime.HostRuntime`.
- Screen-space UI is consumed as ordinary draw items in the
  `RenderViewIds.ScreenUi` view; the legacy `IUIRenderer`, `PaperFrame` overlay
  and Raylib UI renderer files were removed.

### Launch arguments and the Hello Multiplayer voice sample

- Added `LaunchArguments` (`V12-Engine/Core/CommandLine`) and
  `GameRoot.LaunchArguments`. Gamepaks read their switches from the root, with no
  new interface: `--key value`, `--key=value`, `-k value`, bare flags, `--`
  positional separation, and case-insensitive names. NovaV2 publishes Godot's
  user-argument view so both `--host` and `-- --host` work.
- Added `V12-Samples/HelloMultiplayer`, a hostable sample built from the
  Multiplayer Demo that adds voice chat to every avatar:
  - `VoiceMicrophoneComponent` on the local player, `AudioListenerComponent` on
    the camera, and a `VoiceSpeakerComponent` per spawned avatar (the player id
    replicates with it).
  - A marker above each head pulses while that player's voice packets arrive,
    using the new presentation-only `VoiceSpeakerComponent.IsSpeaking`.
  - `M` mutes, `T` toggles push-to-talk, hold `V` to talk.
  - Start with `--host` or `--join <address>`; `run-host.ps1 -Demo HelloMultiplayer`
    still works through the environment-variable fallback.
  - Ships flat (`"Xr": false`) so a desktop launch is not captured by a headset
    runtime. `--xr on` starts VR. The sample logs the loaded world, warns once
    when XR is active and desktop input is ignored, and `V12_MP_DEBUG=1` reports
    the movement axes and position.
  - `HostingWithKeyboard` covers the full path: host the sample, press W, and the
    replicated host avatar must move.
- NovaV2 now enables audio input by default so voice capture works out of the
  box. `--no-mic` disables it, `--input-device <name>` picks a device.
- `VoiceSystem` clears `IsSpeaking` for every speaker before marking the live
  ones, so a player who stops talking stops glowing.
- Voice feedback for the host and for testing:
  - The local speaker's marker pulses from the capture side, so the host can see
    itself transmitting even though it never receives its own packets.
  - `--voice-monitor` plays the microphone back into the `Voice` bus for a
    headphone sidetone.
  - `[Voice] Capture started ...` and `[Voice] Transmit on/off` log the capture
    device settings and the transmit transitions.
- The client welcome now falls back to the `Avatar_<playerId>` name when the
  avatar uid did not arrive, and logs the assigned avatar and position.
- The client now hides its own replicated avatar with `Element.Active = false`,
  and the 3D capture traversals skip inactive elements and their subtrees.
  Removing the mesh components lost the race against the host's component
  snapshot, which put the client's own body back in front of its camera. The
  sample also re-applies the mesh removal every tick as a fallback for a renderer
  that predates the `Active` check.
- `HelloMultiplayer` now uses the engine player stack instead of a copied
  controller:
  - `PlayerRigComponent` samples desktop/XR input and steps the floor rig;
    `PlayerViewRigComponent` follows it with the camera and XR origin.
  - `HelloVoiceInputComponent` owns only `M`/`T`/`V` and a left-click capture.
  - `HelloAvatarSyncComponent` copies the rig pose onto the avatar this peer owns.
    The host assigns each client its avatar, so the engine replicates it through
    the normal element update path; the custom prediction and ack protocol are
    gone.
  - `PlayerRigComponent.Teleport` hands a peer its assigned spawn, so two peers do
    not start inside each other at the scene's authored position.
- `run-host.ps1` and `run-client.ps1` now resolve the renderer build in
  `PURR_HOME/renderers/<name>/<rid>` (preferring `NovaV2.console.exe`) before the
  old fixed releases-folder fallback. `-UseGame` still runs the Godot editor, which is
  much slower; use the renderer build to measure performance.
- Tests: `LocalRig_MovesPlayerAndCamera`, `HostingWithKeyboard`,
  `AvatarSync_FollowsTheLocalRig`, `InactiveElement_IsNotCaptured`.
- Voice capture is paced to one frame per interval, so a buffered input stream
  cannot make the encoder run flat out and steal a core.
- Mouse look uses `BindDeltaAxis`, so raw pixel travel is unclamped and every
  event between updates counts. The old demo path used `BindAxis`, which clamped
  each delta to -1..1 and dropped all but the last one, making the mouse feel
  broken. Left-click now also captures the pointer.
- Desktop pad look and move axes apply a rest deadzone, so a drifting right stick
  no longer yaws the player on its own. `PlayerMotorComponent` gained
  `LookDeadzone` and `MoveDeadzone` for the same reason.

### Remote worlds keep render interpolation

- Fixed a client's view freezing at the pose it had before connecting.
  `GameRoot.FixedUpdate` only captured render poses for the simulated set, and a
  joining client moves its session out of that set when it becomes remote. Every
  element still had its pre-connect snapshot, so `Element.RenderWorldTransform`
  kept blending the last two local poses and capture never saw the rig, the
  camera, or the replicated avatars move again. The replica tick pass now
  brackets its worlds with `BeginRenderPoseSnapshot`/`EndRenderPoseSnapshot`
  too, ending after replication has applied the host's state for the step.
  `RenderPose_RemoteWorldDoesNotFreezeAtThePreConnectPose` covers it.
- `HelloMultiplayer`'s `PlayerViewRigComponent` sets `FloorOffset="0"`. The rig
  and the view rig share one floor element, so the capsule default (`0.9`)
  subtracted a capsule half-height that was not there and left the desktop eye
  0.25 m below the floor. `LocalRig_MovesPlayerAndCamera` now asserts the camera
  sits at `EyeHeight`.

### Replicated poses are not echoed back to their owner

- Fixed remote avatars stepping every other tick on the host. `DirtyTracker`'s
  `WithCaptureSuppressed` scope gated element/component lifecycle capture, but
  `OnElementDirty` and `OnComponentDirty` still queued the pose a peer had just
  sent. The host re-broadcast each client avatar's pose back to its owner, the
  owner applied that stale pose before sending again, and every pose went out
  twice. Remote bodies update once per tick again.
- `SendElementBatch` also skips elements the session does not simulate, so a host
  cannot author a delegated element's pose even if a local component writes it.
  The explicit relay in `RelayElementUpdatesFromClient` is unaffected.
- `DirtyTracker` no longer prints a line per outgoing batch by default. A live
  session emitted one per tick and buried the rest of the log; set
  `V12_NET_DEBUG=1` (or `DirtyTracker.DebugLog`) to get them back.
- `HelloMultiplayerGamePack.OnStart` resolves `PlayerRigComponent.Teleport` by
  signature. `GetMethod("Teleport")` now throws `AmbiguousMatchException` because
  the engine has a yaw overload, and that failed the gamepak start.
  `HelloAvatarSyncComponent` falls back to `Teleport(position, yaw)` on an older
  renderer instead of writing a transform the rig overwrites on the next tick.
- `HelloMultiplayer` no longer sets `SimulationScope.Everywhere` on individual
  rig components. After the welcome, a client gives the local `NonPersistent` rig
  a `Uid` and assigns it to itself in the session authority store, so
  `session.IsSimulatedLocally(rig)` is true and the rig's ordinary `Simulator`
  components tick on the replica world. This is the same pattern as
  `PhysicsPlaygroundNet`, and it means anything else added to the rig (physics,
  scripts, tools) runs too. The assignment is re-checked every tick so a snapshot
  that rebinds the world id cannot orphan it.
- Tests: `DirtyCaptureTests` covers pose and component suppression plus the
  simulating-user send gate; `GamepackStart_FindsTheSpawnTeleportOverload` pins
  the reflection lookup; `ClientGrant_TicksTheLocalRigAndMovesThePresentedCamera`
  covers a client-owned rig session.

### Networked voice chat

- Added `V12.Voice` (`Finite.V12.Voice`), a transport- and backend-independent
  voice pipeline: Opus framing over Concentus, a 16-bit sequence with wrap
  handling, a jitter buffer with reordering, gap timeout and packet-loss
  concealment, a voice-activity gate, and a mono sample ring. No networking and
  no engine reference, so it unit tests and runs in a console tool.
- Added capture to the audio contract as `IAudioCapture` +
  `IAudioCaptureProvider` (kept off `IAudioEngine`, so a playback-only backend
  still compiles). `OwnAudioEngine` implements it over
  `AudioEngine.OpenBufferedInputStream`; `NullAudioEngine` returns a silent,
  wall-clock paced stream for headless runs and tests.
- Added a raw voice channel to the LiteNetLib transport. Voice frames bypass
  `MessageDTO`, BSON and `NetworkCables`: they travel on channel 2 with
  `DeliveryMethod.Sequenced`, and the host relays them to the other clients
  (star topology) after rewriting the claimed speaker id with the connection's
  authenticated id.
- Added `VoiceSystem` (`V12-Engine/Core/Audio`), registered as `"VoiceSystem"`.
  Capture, encode, decode and playback run on their own threads, off the fixed
  step; the game tick only creates channels and writes gain/pan.
- Added `VoiceSpeakerComponent` (a network-fed audio source, positioned like any
  other emitter) and `VoiceMicrophoneComponent` (enable, mute, push-to-talk,
  gain, gate). The listener stays `AudioListenerComponent`, so the scene model
  is the Unity one: a listener hears speakers.
- Extracted the distance-attenuation and pan maths into `AudioSpatialMath`, now
  shared by `AudioSystem` and voice so a speaker two metres away behaves like a
  clip two metres away.
- Fixed LiteNetLib channel configuration: `NetManager.ChannelsCount` defaults to
  1, so every send on channel 1 (unreliable state) was silently dropped and any
  higher channel threw. Both `NetworkHost` and `NetworkClient` now enable three
  channels. This also fixes existing unreliable world updates, which were never
  leaving the process.
- Voice is unencrypted (trusted session) and has no echo cancellation. Use a
  headset; see [`VOICE.md`](VOICE.md).

### Simulating users for vehicles, and the OwnAudio native copy

- `V12.Vehicle` now follows the per-element simulating-user model:
  - `VehicleComponent` stays `SimulationScope.Simulator` for forces and the
    local wheel pose.
  - New `VehicleVisualComponent` is `Replica` and applies synced wheel steering,
    compression and spin on followers.
  - New `VehicleAuthorityComponent` is `Everywhere`; it claims the chassis for
    the local driver when they enter the driver seat and releases it on exit.
    It is the vehicle equivalent of the grabber's claim.
  - `SurfaceZoneComponent` is `Everywhere`, so clients register their follower
    ground bodies in the surface catalog too.
  - The vehicle publishes absolute visual state at 20 Hz (one steer angle, four
    compressions, one spin angle) so a lost packet cannot make a replica drift.
  - `VehicleBuilder` assigns the chassis a stable `Uid` if it has none, which is
    required for delegation. A WorldML car must author `uid`.
  - `VehicleComponent.OnAttach` adds the authority and visual companions when
    they are missing, so builder, WorldML and code-spawned cars all work.
  - `SimulationAuthority` is now public and gained `IsLocalSimulator`, so
    gameplay packages can reuse the grabber's claim/release logic.
- Fixed the NovaV2 editor build leaving `ownaudio_ffi.dll` in the NuGet package:
  Godot editor builds are RID-less, so native package assets were not copied to
  `.godot/mono/temp/bin/Debug`. The audio engine then failed with
  `DllNotFoundException: ownaudio_ffi`. `NovaV2.Host` now copies the current
  RID's OwnAudio native tree next to the host assemblies. The exported renderer
  already had the DLL, which is why that path kept working.
- `OwnAudioSharpVersion` is a root MSBuild property shared by
  `V12.Audio.OwnAudio` and the host copy target.

### Vehicle package, seats and cylinder meshes

- Added `V12.Vehicle` (`Finite.V12.Vehicle`), a renderer-agnostic package that
  builds on `V12-Engine`, `V12.Physics` and `V12.Basic`:
  - `VehicleComponent` is the composition root; `WheelComponent` carries one
    wheel's mount, suspension, steering, drive/brake share and tire preset.
  - `VehicleDynamics` is a testable raycast-suspension model: spring-damper
    suspension, friction-circle tire forces, combined lateral/longitudinal
    slip, handbrake grip loss, anti-roll, downforce and drag.
  - `TirePresets` (street, sport, slick, drift, offroad, ice, ...),
    `SurfacePresets` (asphalt, concrete, rubber, grass, gravel, snow, ice,
    slippery, ...), `TransmissionPresets` (street5, race6, buggy4, electric,
    kart) and `VehiclePreset` recipes (sedan, sport, drift, buggy, kart, van).
  - `SurfaceZoneComponent` and `VehicleSurfaceCatalog` map a ground physics
    body to a surface without scanning the world.
  - `VehicleBuilder` spawns a chassis, four wheels, an open cockpit, lights and
    a driver seat; the add-wheel/add-seat helpers stay public for custom cars.
  - `DesktopVehicleInputSource` binds keyboard and pad to the same intent;
    `NullVehicleInputSource` and `RemoteVehicleInputSource` cover headless
    tests, replays and network drivers.
- Added `SeatComponent`, `SeatMotionMode` and the player command/body support
  needed to sit a `PlayerRigComponent` on a carrier:
  - `PlayerCommand` gained an absolute position/orientation override, so a
    seated mode still leaves the body step as the only writer.
  - `PlayerBody` gained an optional full orientation; seated players inherit a
    vehicle's pitch and roll.
  - `PhysicsBodyComponent.SuspendSimulation()` releases the backend body while
    an occupant owns the element pose, and resumes by recreating it from the
    element transform.
- Added `IPhysicsBackend.Raycast(ray, ignoreBody, out hit)`, with a default
  fallback and a Bepu implementation. Vehicle wheel probes start inside the
  chassis collider and must ignore it.
- `MeshComponent` now generates real cylinder geometry instead of falling back
  to a box. Vehicle wheels use `CylinderMesh` directly as well.
- `PlayerViewRigComponent` and `PlayerMotorComponent` now resolve their body in
  a C# scene where root elements are siblings, not only inside a parsed WorldML
  root. This fixes the named-body lookup for scene builders.
- Added `V12-Samples/VehicleDemo`: a dusk test yard with asphalt, ice, rubber,
  concrete, gravel and oil surfaces, slalom cones, two ramps and four preset
  cars. F seats the player; the vehicle's driver gate keeps empty cars parked.

### WorldML schema

- Added `Docs/worldml.xsd`, an XSD 1.1 schema generated from all `ComponentBase`
  types in the engine modules (142 at the time of writing). It validates the
  `World` root, `Element`, `LocalTransform`, templates, the canonical
  `<Component type="...">` form through XSD 1.1 `xs:alternative`, and the terse
  `<MeshComponent ...>` form. Unknown component types fall back to `xs:anyType`,
  and component child blocks are skipped, so new assemblies keep loading.
- The schema accepts both the serializer's PascalCase properties and the
  camelCase spelling older templates use (`ColorR` and `colorR`), plus
  parser-only input aliases such as `MeshRendererComponent.Mesh`. Element
  attributes are strict unless `template=` is present; a template element
  accepts any extra attribute as a `${key}` override.
- Added `tools/WorldMLSchemaGen`, the reflection-based generator behind the
  schema. Run it after adding or changing a component; `--probe <dir>` adds a
  game assembly that defines its own components. XSD 1.1 is required because
  .NET's `System.Xml.Schema` only implements XSD 1.0.
- Corrected the `List<string>` examples in `WORLDML.md`,
  `COMPONENT_REFERENCE.md` and `BUILDING_GAMES.md`: the attribute is named after
  the property, so `TabsComponent` uses `Tabs="a,b"`, not `Items="a,b"`.
- The schema accepts the legacy no-op `type` attribute on `<Element>` (the
  parser ignores it) so existing templates such as
  `V12-Engine/Templates/Default.xml` keep validating.

### Runtime controls and submit-driven subviewports

- Added `IPerformanceSettings` (`TargetFps`, `VSyncEnabled`), reachable through
  `GameRoot.PerformanceSettings`. NovaV2 defaults to 60 FPS and accepts
  `--max-fps <n>`; `0` means uncapped. XR temporarily uncaps the loop so the
  headset owns pacing and restores the desktop cap when XR stops.
- `IWindowService` gained `Width`, `Height` and `TrySetResolution` as default
  interface members, so existing hosts keep compiling. NovaV2 implements them
  on `GodotWindowService`.
- Added `GameRoot.Window`, `GameRoot.RendererStatus` and `GameRoot.UiPresentation`
  convenience properties.
- Added `IUiPresentation` with `UiScaleMode` (`Stretch`, `DesignSizeCentered`,
  `KeepAspect`, `KeepAspectCentered`). Changing the mode only changes the
  presentation rect; the Paper design surface is not re-laid out.
- Added `RenderTargetUpdatePolicy` to `RenderTargetDesc`. `OnSubmit` (default)
  makes `NovaV2Renderer` re-arm the submitted frame's viewports and present
  target with `SubViewport.UpdateMode.Once`; idle frames no longer keep hidden
  viewports or the UI rendering. `Continuous` preserves the old `Always`
  behaviour for renderers that need it.
- `NovaV2Renderer.GetFPS()` falls back to the configured cap instead of a stale
  Godot frame count, so a capped editor reports its real loop rate.
- V12 Studio's Game tab now displays the Scene render target instead of
  rendering the same world a second time, and the editor pins its desktop cap
  to 60 FPS.

### UI invalidation

- `GameRoot` now separates 3D render invalidation from UI invalidation:
  `MarkRenderOnlyDirty()` requests a 3D frame without recapturing the UI, while
  `MarkUiDirty()`/`MarkRenderDirty()` invalidate both. Transform changes use the
  render-only path, so a moving camera or gameplay object no longer forces every
  UI element through `CaptureUI()`.
- `NovaV2Runtime` caches the last `UIFrame` and `PaperFrame`. When only the 3D
  scene is dirty, it reuses both and skips `CaptureUI()`, `Paper.Apply()` and
  `Paper.step()`. Pointer/keyboard input, resize, device recovery and UI
  property changes still invalidate the UI. `UiFrameContext` gained
  `UiChanged` so the frame producer can reuse world-canvas frames too.
- UI component property changes are classified automatically: engine UI
  components (namespace `V12.Components.UI` or category `UI`) and the Origami
  dock/code-editor components mark the UI dirty; mesh, material, light, camera
  and other scene components only mark the 3D frame.
- `Element.AddChild` skips the sibling membership scan for fresh children,
  removing the quadratic build cost for wide flat UI trees. Component attach
  uses a cached `ComponentEntryAttribute` lookup and a direct dirty-event call
  instead of per-add reflection.
- `ProwlPaperRenderer` now gives Paper a larger atlas and text-layout budget
  (2048px initial atlas, 2048 layout entries) instead of the toolkit defaults
  (1024px / 256), and caches parsed `#rrggbb` colors.
- NovaV2's texture loader rasterizes each monochrome SVG icon once and tints
  the cached mask per colour, instead of re-reading and re-rasterizing the SVG
  for every icon/colour pair. World-canvas pointer feeding only invalidates the
  UI when the pointer actually changes.

### Model import

- Model files are now imported into ordinary scene content instead of a live
  component. `ModelImporter.Import(parent, path, options)` builds the tree once;
  the generated elements are persistent, and `ModelInstance` is provenance
  metadata that can be deleted without removing them. This replaces the old
  `ModelInstance` rebuild / `NonPersistentComponent` behaviour.
- Static parts are `StaticMesh` + `MeshRendererComponent` + `MaterialComponent`.
  `StaticMesh` stores `SourcePath` + `PartIndex`; vertex arrays are runtime data
  and are not serialized. `MeshRenderer` was renamed `MeshRendererComponent` and
  keeps the old name as a `[ComponentAlias]`, so existing `type="MeshRenderer"`
  worlds still load.
- Skinned parts are `SkinnedMeshComponent` + `SkinnedMeshRendererComponent` +
  `MaterialComponent`, driven by `SkeletalManagerComponent` +
  `SkeletalPlayerComponent`. The manager no longer generates or owns part
  elements. `V12-Samples/SkinnedCharacter` and `V12-Samples/AvatarXR` import
  their tree from the gamepack.
- Removed `MeshAsset` and `IModelMaterialSource`; `MaterialComponent` is the
  single material path.
- Assimp is now the only model importer, including skins, bone weights and
  clips. `V12.Skeletal` no longer depends on Prowl.Clay. `SkeletonAsset`,
  `SkeletalMeshPart`, `SkeletalClipData` and `BoneLocal` moved into the engine
  (`V12.Components.Renderables`) so the importer can produce them.
- Embedded model textures are extracted to a per-user content-addressed cache
  (`%LOCALAPPDATA%/V12/models/v1/textures`, XDG/Library equivalents) and
  referenced as `v12://cache/models/v1/textures/<sha>.<ext>`. The resolver
  mounts `cache` automatically and the cache is safe to delete; missing files
  are re-extracted on the next import.
- `ModelLoader` now caches one `ModelDocument` per resolved path, shared by
  every part. `ModelLoader.ClearCache()` drops it after content changes.
- Added `V12.Architecture.Tests/ModelImportTests.cs` covering static import,
  skinned import, WorldML round-trip and geometry reload from the source
  reference.

### Added

- `V12.Basic.Components.Origami.FileDialogComponent` exposes Prowl's
  `OrigamiUI.FileDialog` as an ordinary V12 component. It captures into a new
  `UIWidgetKind.FileDialog` node, so a Paper host can open the shared Origami
  browser as a modal overlay or draw the same browser inline in the element's
  own rect. `Mode` (open/save/select folder), `StartPath`, extension `Filters`
  and `FilterLabels`, `Inline`, `Width`/`Height` and a named `Action` are
  authored on the component; the chosen path lands in `Result` and the
  `OnCompleted` delegate. `AutoOpen` lets a WorldML-authored dialog show itself
  without script code. A dialog placed under a world-space canvas
  (`CanvasComponent.ScreenSpace="false"`) renders inline in that canvas; world
  surfaces no longer paint the screen-space modal stack, which previously drew
  the dialog into the world texture as well as the screen. `V12.Paper.ProwlPaperRenderer` now pumps
  `OrigamiUI.Modal.Draw`, which is also what makes the dialog visible, and
  turns an Escape dismissal into a cancel callback.
  Contract scripts get a new `V12.FileDialog` binding module
  (`Open`, `Show`, `Cancel`, `IsOpen`, `Result`, `Configure`, `SetInline`,
  `Attach`), and `V12.Components.AddComponent(id, "FileDialog")` attaches the
  component without naming the C# type. Covered by
  `V12.Architecture.Tests/FileDialogCaptureTests.cs`.

- NovaV2 Debug builds embed `V12.MCP.Probe`, the in-game half of V12 MCP. The
  `Debug` and `ExportDebug` configurations reference the probe and start it from
  the CLR when a `--mcp*` switch is present, so a packaged run (Android APK,
  Quest, a release-folder desktop build) can serve the inspector without a
  `modules/` folder, which `System.IO` cannot see inside a package anyway. A DLL
  in `modules/` still wins, so a desktop session can test a newer probe without
  rebuilding the host; the embedded copy stays inert without a switch; and
  `ExportRelease` carries neither the reference nor the code
  (`-p:V12EmbedMcpProbe=true` opts a release build in). The host now recognises
  any `--mcp-*` switch, not just `--mcp`, as the request to start it.
  `docs/BUILDING_FOR_ANDROID.md` gains an MCP section with the two preset
  settings a device needs: `permissions/internet=true` (Android requires it for
  any socket, including a loopback listener) and a fixed
  `--mcp-token`/`--mcp-port` pair for `adb forward`, because the handshake file
  lands in app-private storage the desktop client cannot read.

- The engine loop is host-fed. `GameRoot.RenderPipeline` takes an
  `IRenderFramePipeline`, and `V12Tick` calls it once after the fixed-step
  update; the engine no longer resolves a renderer or builds a packet/UI feed
  itself. `IRendererStatus` is the optional probe surface (`GetFPS`,
  `GetAllInfo`, screen size, `LockMouse`) kept separate from the frame
  contract. NovaV2 assigns itself as the pipeline; a snapshot backend can use
  the same hook to apply `GameRoot.CaptureFrame()`. `GameRoot.BuildRenderPacket()`
  keeps the packet DTO available to hosts that still want it.

- `V12-Samples/SpaceFlight` accepts a gamepad as well as the keyboard. The
  single `InputActionMap` now binds pad sources beside the existing keys: left
  stick yaw/pitch, right stick chase-camera pan/tilt, LB/RB roll, RT
  proportional thrust, A/B prograde/retrograde burns, X attitude cycle, Y
  camera toggle, d-pad left/right time warp and up/down zoom, Back orbit reset.
  Sticks pass through a per-axis 0.18 deadzone
  (`SpaceFlightInputComponent.ApplyDeadzone`) that rescales the surviving
  travel, so a resting pad cannot drift the ship, and `Update` negates pad Y
  against the `W`/Up convention. `ApplyThrust` takes a 0-1 level so the trigger
  throttles the engine without changing the Space full-throttle path,
  `ThrustPlumeComponent.Level` scales the exhaust cone to the same value,
  `ApplyZoom` centralises the wheel and d-pad notches, and the sample README
  documents the pad map.
- Physics is instrumented for Tracy end to end, so a frame can be split between
  the Bepu step and the engine-side body sync. `PhysicsService.Step` breaks out
  force flush, the per-substep gravity snapshot, damping/rotation locks,
  `Simulation.Timestep`, ground probes and trigger pairs; body and shape
  creation/destruction and raycasts get their own zones; and the shared player
  rig, grabber and view rig report under the same `Physics.*` band
  (`V12Profiler.Colors.Physics`). Plots cover body/static/trigger counts, substep
  count, ground-probe count and mesh-collider triangle count.
  `V12Profiler.BeginZone` now caches Tracy source locations per call site, so the
  new zones cost one dictionary lookup instead of an allocation per call and no
  longer grow Tracy's source table every frame. `docs/WORKING_ON_V12.md` gains a
  Profiling section listing the zones and plots.
- `Docs/WORLDML.md` is the complete WorldML reference: document and root rules,
  the three component dialects and their type-resolution order, every property
  source (attributes, `<Property>`, leaf children, `<Value>` blocks, list blocks,
  reference selectors with `#`/`[n]`/`@uid` forms), template overrides and
  `${key}` behaviour, transform parsing including the Euler-degrees and legacy
  quaternion forms, serializer round-trip rules, and hot reload. Built from
  `WorldMLParser`, `WorldMLSerializer` and `WorldTemplateProvider`, so it records
  the actual behaviour (two claims in `WORLDML_BINDINGS.md` were stale: scalar
  public fields *are* set, and a custom component `name` *is* written back).
  `BUILDING_GAMES.md` §4 now summarises it and links it.
- `Docs/CONTRACT_TIME_AND_CALENDARS.md` covers in-universe date-time for Contract
  scripts: why the shipped `DateTime.Now()`/`Time.Now()` bindings are wall clock
  and unusable in simulation, the integer `SimulationTick` to Gregorian
  derivation (exact 5,184,000 ticks/day at 60 Hz, constant epoch,
  `DateTimeKind.Unspecified`), warp/pause/replay behaviour, the per-peer
  `SimulationTime` gap for co-op, and two ways to expose the clock to scripts.
  `BUILDING_GAMES.md` determinism rules gain the matching rule 9.
- `tools/pack-v12-contract-bindings.ps1` builds `V12.Bindings` and packs the
  engine assemblies it needs into a bindings-only `V12.Bindings.coi`
  (`ccl pack --bind`, empty `modules`, seven `bindings/*.dll`), verifies the
  manifest and binding count by reopening the archive, and can `ccl install` it
  into a game project so `V12.World`/`V12.Components`/`V12.Assets`/
  `V12.Registry`/`V12.Script`/`V12.Log` resolve with no `--bind`.
  `Docs/CONTRACT_BINDINGS_PACKAGE.md` documents the artifact, the module
  inventory, and the two known blockers: the `vcsdk new` template's
  `import V12.Core` style needs facade modules that `ccl bindgen` cannot
  currently produce for `V12.dll` (missing `Origami` on the probe path), and
  raw bindings-only packages are fixed at version `1.0.0`.
- `vcsdk new net --language <cs|vb|fs|gs>` scaffolds a C#, Visual Basic, F# or
  G# game pak, each with its own bundled template (`net`, `net-vb`, `net-fs`,
  `net-gs`) and project file (`.csproj`, `.vbproj`, `.fsproj`, `.gsproj`).
  `DotnetLanguage` is the single descriptor for the language's project and
  source extensions, so `vcsdk build`, `pack` and `serve` discover and watch all
  four. Packing stays language-agnostic because every project publishes through
  `dotnet publish`; `--live-scripts` is rejected for anything but C#, since the
  renderer's load-time compiler is Roslyn C#. The G# template pins
  `Gsharp.NET.Sdk/0.5.767`.
- V12 MCP now discovers the probe's handshake file automatically. With no
  `V12_MCP_TOKEN`, the client reads `%TEMP%/v12-mcp/probe-*.json`, ignores dead
  or reused PIDs, matches an explicit `V12_MCP_URL`/`V12_MCP_PID`, and refuses
  with the candidate list when several games match. An explicit token still
  wins, and a 401 makes an auto-discovered client reread the handshake once
  before failing.
- V12 MCP secures network binds with TLS. A non-loopback probe bind generates a
  per-process self-signed certificate, advertises the public certificate and its
  SHA-256 pin in the handshake, and refuses plaintext unless both `--mcp-no-tls`
  and `--mcp-allow-insecure` are passed. The client pins that certificate instead
  of trusting a CA. Loopback stays HTTP unless `--mcp-tls` is passed.
- `find_lights` and a `kind` filter (`light`, `mesh`, `camera`) match a
  component family, so point, spot and generic lights are all reachable without
  guessing `GenericLightComponent`. `find_lights` uses `components=types`, which
  returns component identity without property bags.
- MCP snapshots are compact by default: the derivable 4x4 `worldTransform` is
  omitted, an empty `uid` is omitted, and `components=types` omits property
  bags. `get_element(full=true)` and the probe's `full=true` add the matrix back.
- MCP component property values are now plain JSON where the type is obvious:
  `"Shape": "Box"`, `"IsTrigger": false`, `"Width": 1`. Vectors, quaternions,
  references and collection counts stay structured (`{x,y,z}`, `{x,y,z,w}`,
  `{"element": id}`, `{"list": count}`), and the probe still accepts the old
  `{kind, flag, number, text}` value shape on commands. `get_tree` and
  `find_elements` also show `uid=<guid>` for pinned elements.
- The V12 inspector API (`/v1/inspector/*`) backs the mobile inspector:
  screenshots, tap-to-inspect (`IViewportRegistry` + `SceneQuery`), renderer
  applied-state beside the V12 element, performance, logs/timeline, watches,
  named snapshots and diffs, wait/step, journal-backed undo/revert/export, and
  preview-first token-redacted bug bundles. Matching MCP tools mirror the routes.
- Inspector screenshots capture the composed root viewport instead of the
  UI-only overlay, report `width`/`height`/`blank`, and `get_screenshot` returns
  an MCP `image/png` content block so image-capable clients show the frame.
  `pick_element` excludes the active camera's own player body and camera element
  by default (`includePlayerBody=true` opts in); held objects stay pickable.
- Inspector input data is filtered by default: the timeline deadzones and
  deduplicates axis samples, keeps one return-to-zero edge, and `raw`/`inputs`
  select the old behaviour. Bug-report inputs are opt-in and use the same
  filter, so raw axes no longer dominate the bundle.
- `get_performance` labels which clock produced each timing and samples the
  merged report every 500 ms, adding `min`/`avg`/`max`/`worst` history for frame,
  FPS, update/fixed-step, physics, GPU, allocation and draw calls.
  `get_render_state` reports emission enabled, colour, energy, operator and
  texture (plus blend mode) so a rainbow or over-bright material is diagnosable.
- A scene command that omits `worldId` now writes the resolved world id back
  onto itself, so the journal, replay and `export_changes` show the world that
  was actually changed instead of an all-zero Guid.
- `IRenderCapture` and `IRendererInspection` in `V12.Rendering` let a backend
  expose frame readback and the transform/material it actually applied. NovaV2
  implements both; requests are drained on the Godot main thread through
  `ProcessDebugRequests`.
- `RecentLogSink` keeps a bounded in-memory log tail stamped with the simulation
  tick, and `GameRoot.CaptureEnginePerformance` exposes update/fixed-step timings
  and managed memory. `IPerformanceStats` lets a host add frame/FPS/physics/
  draw-call and video-memory metrics; NovaV2 implements it from Godot monitors.
- `GameRoot.RequestFixedSteps` queues exact fixed steps for the host update,
  including while paused, so `step_ticks` and "advance N ticks" never re-enter
  the simulation from an HTTP thread.
- NovaV2 accepts `--fps-log` as a command-line flag, in addition to the
  `V12_FPS_LOG=1` environment variable. Android apps have no shell environment,
  so the flag can be set in the export preset's `command_line/extra_args` to get
  `[FPS]` avg/max CPU, wall time and managed allocation per frame in logcat.
- `V12.Host` (`Finite.V12.Host`): a renderer-agnostic host that owns pak
  selection and the `GameRoot` lifecycle, so renderer backends no longer load
  games. `V12PakResolver` picks the archive in a fixed order (explicit path, dev
  inbox, `game.json` descriptor, executable-name compatibility), and `V12Host`
  loads it, starts its gamepaks, selects a world, and runs headless when no
  `IRenderer` is registered. `V12GameDescriptor` replaces name-based discovery,
  so a build is selected by data instead of by what the executable is called.
  NovaV2's shell now delegates pak resolution to it and keeps only Godot
  resource-path handling.
- `vcsdk pack`, `vcsdk build` and `vcsdk serve` write a `game.json` launch
  descriptor beside each pak (`{ "pak", "world", "engine", "xr" }`). The host
  reads it, so the executable name is no longer what selects a game, and a
  shipped build can be renamed freely. NovaV2 reads an embedded `res://game.json`
  through `FileAccess` before falling back to the archive at the package root.
- Split paks: `vcsdk pack`, `build` and `serve --split <size>` write
  `<name>.partNNN.v12pak` parts plus a `game.json` `parts` list.
  `V12PakPartStream` rolls the parts while packing, `V12PakMultiStream` joins
  them for the loader (seek included), and pak discovery never mistakes a part
  for a whole archive. A one-part build is renamed to the plain `.v12pak`, so
  nothing changes for small games. Each part's `bytes` and `sha256` are recorded
  in `game.json` (`partInfo`) as the writer streams it; `V12PakParts.Verify` and
  `V12HostOptions.VerifyParts` use them for integrity and resumable delivery.
- Pak load diagnostics: `V12PakLoadResult.Diagnostics` carries structured,
  actionable entries with a detail and a fix hint (`V12PAK101` bad `bin/`
  dependency, `V12PAK102` bad gamepak DLL, `V12PAK103` C# compile failure,
  `V12PAK105` missing dependency, and peers). A fatal load throws
  `V12PakLoadException` with the same structure. `V12Host` logs them and exposes
  them, and NovaV2 forwards them through `GD.PushWarning`/`PushError`, so a
  headset log names the DLL and what to check.
- NovaV2 renders those diagnostics on screen as well as in the log: a contained
  text panel in flat mode and a world-space label attached to the headset camera
  in XR. `F8` toggles it, and it dismisses itself after 30 seconds.
- `NovaV2Runtime` delegates pak selection, loading, shader registration and the
  pak cache to `V12.Host`. The renderer assembles its own backend, presentation,
  input and XR services, then asks the host to run the game.
- `NovaV2` is split along the renderer boundary. `NovaV2.Shared` now contains
  only the Godot backend and presentation host and references just
  `V12-Engine` + `V12-Rendering`. The runtime loop, pak selection, input bridge,
  audio, Paper UI, XR and hot reload moved to `NovaV2.Host`.
- Engine-side inverse kinematics: `SkeletalIk.SolveCcd` is a backend-neutral CCD
  solver over parent-space bone transforms, and `SkeletalIKComponent` binds named
  chains to ordinary target elements. `SkeletalManagerComponent.PoseUpdated`
  fires after the animation sample so IK writes survive the next frame.
  `V12-Samples/AvatarXR` loads CesiumMan and solves its arms and neck toward the
  XR head and hand elements, so the player can wear the model. The renderer only
  receives the solved bone transforms.
- `SkeletalIk.SolveTwoBone` adds an analytic two-bone solve with a pole
  direction, so elbows and knees stop taking an arbitrary CCD bend plane.
  `SkeletalIKComponent` chooses it for arm/leg chains, keeps CCD for the neck,
  auto-scales the avatar to the headset eye height, supports a floor offset and
  can swap hand chains for a mirrored model.
- `SkeletalIk.SolveFabrik` adds FABRIK on the same parent-space transforms. It
  solves joint positions with backward/forward passes, fixes segment lengths by
  construction and keeps the incoming bend plane, so long chains such as a spine,
  neck or tail settle in fewer passes than CCD without stretching.
  `SkeletalIKComponent.Solver` selects `Ccd`, `TwoBone` or `Fabrik` per rig. Chain
  resolution now verifies that each bone is a child of the previous one and logs
  the broken link instead of silently skipping the solve.
- `SkeletalPoseSolver` composes a skeleton once per frame, solves every chain
  against that one model-space pose, then writes the parent-space locals back
  once. `SkeletalIKComponent` now drives the neck and both arms through it
  instead of composing and writing three times, so later chains see the bones
  earlier solves moved. Scratch arrays are reused, so a steady-state solve does
  not allocate.
- `V12.Basic.Player.PlayerRigComponent` is the one-player composition root:
  `PlayerIntent` from exactly one `IPlayerInputSource` (desktop, XR, remote,
  replay or `NullInputSource`), through exactly one `IPlayerMotionMode` (walk,
  fly, swim, climb, seated, vehicle), to one `PlayerBody` write.
  `RemoteInputSource` carries intent from the network and runs the same local
  pipeline, so a remote player is a data source rather than an inactive rig.
  Tests cover null input, remote intent, mode transitions and the single
  transform write.
- Shared player input sources and the first motion mode: `DesktopInputSource`,
  `XrInputSource`, `RemoteInputSource`, `NullInputSource` and
  `WalkMotionMode`, with `PlayerRigComponent` flags (`XrInput`, `DesktopInput`,
  `NullInput`, `Walk`) so a scene can declare `XrInput="True" Walk="True"`.
  `HelloXR` and `AvatarXR` now use the rig for movement; their controllers keep
  only game verbs.
- Player command and body-step split: `PlayerCommand` (`DesiredVelocity`,
  `Force`, `Impulse`, `Jump`) and `IPlayerBodyStep` with `KinematicBodyStep` and
  `PhysicsCharacterBodyStep`. `IPlayerMotionMode.Tick` now emits a command
  instead of writing the body, and `WalkMotionMode` follows that contract.
  `PlayerRigComponent` exposes `BodyStep`, `PhysicsBody` and `JumpSpeed`, and
  resolves the owner's `PhysicsBodyComponent` lazily. This is the seam the
  prediction overlay and Boneworks-style physics will use; see
  [`PLAYER_PHYSICS_AND_PREDICTION.md`](PLAYER_PHYSICS_AND_PREDICTION.md).
- `WalkMotionMode` now shapes desired velocity with ground and air acceleration,
  friction and jump instead of snapping to full speed. Body steps are split into
  `Read` (before the mode) and `Apply` (after it), so a physics mode sees the
  current body state, including `IsOnFloor`, before deciding to jump.
- `ComponentEntryAttribute.ExclusiveGroup` enforces cross-type exclusivity on an
  element, which `SingleInstance` cannot do (it only covers one type). The check
  lives in `V12.Components.ComponentRules.EnsureExclusiveGroup` and runs from both
  `Element.AddComponent` and the `IWorldElement` default, so WorldML, scene
  commands and network sync all respect it. A scene with two claimants fails at
  load with the group name in the message. `CSharpComponentRegistry.TypeEntry`
  exposes the group for the Add Component menu. `PlayerRigComponent`,
  `PlayerMotorComponent` and `LocomotionComponent` share the `PlayerMotion` group,
  so a half-migrated player cannot hold a rig and a legacy mover at once.
- Physical walk on a dynamic rigid body: `PhysicsDynamicBodyStep` accelerates
  toward the desired velocity with an impulse capped by `GroundAcceleration` /
  `AirAcceleration`, jumps with an upward impulse and leaves contacts and gravity
  to the backend. `PlayerRigComponent` picks it when the owner's body is not a
  character controller, so `PhysicsBody="True"` works for both. `IPlayerBodyStep`
  gained `WritesBodyTransform`: a physics step returns false
  because `PhysicsLocomotionSystem` syncs the element from the post-step pose,
  and the rig no longer overwrites that with a pre-step read. `PlayerRigComponent`
  gained `ExternalVelocity` (carrier/platform velocity added to the mode output)
  and `Physics`/`PhysicsComponent` accessors. `ExternalVelocity` is the surface
  velocity under the player: the rig copies it to `PlayerBody.CarrierVelocity`
  and the walk mode shapes relative to it, so a moving platform carries the
  player instead of compounding with its own velocity.
- Dynamic bodies can report grounded state: `PhysicsBodyDesc.GroundProbeDistance`
  and `PhysicsBodyComponent.GroundProbeDistance` configure the downward probe that
  feeds `IPhysicsBody.IsOnFloor`. It defaults to the old behaviour (character
  controllers probe half their height plus 0.15m, dynamic bodies do not probe), so
  a dynamic character capsule must opt in before it can jump or read a platform
  carry condition.
- The split player is now the sample shape. `PlayerViewRigComponent` carries the
  desktop camera, XR origin, hands and room-scale travel for a body that lives on
  another element, so the rig can sit on the simulated capsule. It reads the
  rig's yaw and pitch and its `Body`, and never writes the body. `AutoInputSource`
  picks the XR controllers when `XRTrackingService` is registered and the
  keyboard/mouse otherwise, still as one exclusive source. `PlayerIntent` gained
  `LookDelta` (mouse travel in radians) next to `Look` (a held-device rate), and
  the rig gained `ViewPitch`, `AddTrackedOffset`, `ResetToSpawn`,
  `ResetRequested`, `FallResetHeight` and `IsXr`. `PhysicsPlayground` migrated to
  a dynamic capsule on the rig: the legacy `PlayerMotorComponent` and
  `LocomotionComponent` are gone from the scene, the platform carry feeds
  `ExternalVelocity`, and the ground probe is on so jump works.
- Player look input is split by device kind: `PlayerIntent.Look` is a held-device
  rate (keys, sticks) and `PlayerIntent.LookDelta` is mouse travel in radians.
  `DesktopInputSource` fills both, so desktop look is no longer frame-rate
  dependent. `XrInputSource` normalises the right stick above `TurnDeadzone` and
  leaves the rate to the rig's `LookSpeed`; jump is sampled on press, not while
  held, so a dynamic capsule cannot autohop.

- `V12PakLoadResult.Unload()` is the inverse of loading a pak. It closes the
  pak's world sessions (or detaches the trees when a world was never focused),
  removes its worlds from `GameRoot.Worlds`, restores the previous
  `AssetResolver`, stops and removes its gamepaks, drops its compiled component
  source keys, unloads its collectible `CSharpScriptLoadContext` generations,
  unlinks its assemblies from `V12LinkedAssemblies`/`CSharpScriptImages`, drops
  its `bin/` and native probe directories, and forgets the pak in the per-root
  loaded set. `Dispose()` keeps its documented meaning (release the reader,
  leave the content alone). A pak that ships `paks/*.dll` still cannot be
  replaced in-process because those load into the host's non-collectible
  assembly context; `Unload()` makes the content-only and `CSharpScripts` cases
  re-loadable and makes teardown testable.
- `vcsdk serve --reload` pushes each successful build to a connected Android or
  Quest device and relaunches the app, replacing the manual `adb push` /
  `am force-stop` / relaunch sequence. Options: `--device <serial>` (defaults to
  the only connected device), `--package <id>` (defaults to
  `V12_ANDROID_PACKAGE` or `package/unique_name` in `export_presets.cfg`) and
  `--inbox <dir>` (defaults to
  `/storage/emulated/0/Android/data/<pkg>/files/v12inbox`). The pak is written
  as a fixed `dev.v12pak`, so no cleanup is needed on device. NovaV2 prefers
  that inbox over the pak in its own package, which means one installed APK and
  a fresh process per build instead of an in-place pak swap. Reload failures
  never fail the watch loop.

- `Finite.V12.All`: a dependency-only metapackage covering `Finite.V12`,
  `.Basic`, `.Physics`, `.Gravity`, `.Rendering`, `.Audio`, `.Audio.OwnAudio`,
  `.Paper`, `.Editor`, `.Pak`, `.Skeletal` and `.Voxel`. It ships no assembly;
  its ProjectReferences become package dependencies. `vcsdk sync` and
  `tools/pack-purr.ps1` publish it, so a project can reference one package
  instead of listing every module. `V12.Bindings` stays separate (Roslyn) and
  arrives transitively through `Finite.V12.Pak`.
- `V12.Bindings` is now published to the Purr feed from its existing home at
  `V12.Basic/libs/V12.Bindings`. It is a first-class package without moving the
  project, so `V12.Basic`'s standalone layout and `V12.Bindings.Tests` keep
  working.
- `tools/pack-purr.ps1` packs the full module set: Physics, Gravity,
  `V12.Bindings`, Skeletal and the `Finite.V12.All` metapackage are no longer
  missing from a pack-purr-only feed.

- Value writes are now authority-gated. `SyncNetworkBridge` resolves the sending
  peer to its host-assigned player id and `SyncChannel.AcceptIncomingKey` drops a
  key when that player does not simulate the element; the host relays only the
  surviving entries. `SyncKey.TryParseElement` maps the scoped key
  (`world/{w}/element/{uid}/component/{uid}/{field}`) back to an element. This
  closes the hole where any peer could write any `SyncValue<T>` or `[Sync]` field.
  `SyncBatchBuilder.BuildBatch` gained an overload that rebuilds a batch from
  filtered serialized entries.
- Ownership epochs are enforced and replayed. `EntityAuthorityStore.Apply`
  rejects a stale or duplicate epoch, release keeps the epoch history instead of
  deleting the entry, `HasDelegatedEntities` became a counter, and a joining
  client receives the current assignment map after the snapshot.
- `SyncValue<T>` has native codecs for `byte[]`, `int[]`, `uint[]`, `float[]` and
  `double[]` (length + raw values) instead of the JSON fallback, which expanded
  them roughly tenfold. `MeshComponent`'s buffers are the first beneficiary.
- `V12-Samples/PhysicsPlayground` has optional multiplayer (`V12_MP_MODE`,
  default `off`). Host replicates the yard; a grabbed crate is delegated to the
  grabbing client, which steps it; everyone else follows. The local rig is
  `NonPersistentComponent` and a client makes it its own simulating user locally
  so the controller, motor and camera keep ticking on a replica world. Grabbable
  props got stable `Uid`s (delegation requires one).

- Wire compression. `AncientCompressor` actually compresses now: payloads of
  `MinBytesToCompress` (512 B) or more go through Brotli (quality 3, window 22)
  behind a self-describing `V12C` header carrying the codec and the original
  length. Small payloads, incompressible payloads and already-compressed payloads
  are returned as raw BSON, so a 60 Hz value batch pays no header and a second
  compression pass adds nothing. Raw BSON still decodes, so the reader is
  backward compatible with uncompressed payloads from the same build.
  The delivery decision uses the serialized size, so a large element update that
  compresses under the MTU now stays on the unreliable channel instead of
  escalating to reliable. Documented under "Compression and delivery" in
  `V12-Engine/Docs/NETWORKING_GUIDE.md`. Tuning:
  `AncientCompressor.MinBytesToCompress`, `BrotliQuality`, `BrotliWindow`, plus a
  512 MB decompression cap.
  Tests: `V12.Architecture.Tests/WireCompressionTests` covers the shrink+round
  trip, the no-header small path and the incompressible path.

- `[Sync]` field binding (`SyncFieldBinder`, `ISyncValueProvider`). Marking a
  field or property on a component now replicates it without any per-component
  plumbing: a cached per-type schema creates one `SyncValue<T>` per member
  (key = member name, or `[Sync("key")]`), polls it once per fixed tick on the
  peer that simulates the element, and writes remote updates back into the
  member. A property setter that calls `MarkDirty` no longer echoes the update
  onto the wire (`ComponentBase.IsApplyingRemote`); the render refresh still
  runs. Accessors are compiled once per member.
  Explicit `SyncValue<T>` members keep working unchanged and are discovered
  alongside the bound fields — `[Sync]` for ordinary user-facing values,
  `SyncValue<T>` when you want to control when a large value is sent.
  `SyncValue<T>` gained an opt-out from the process-wide registry so bound fields
  do not pollute it, `ISyncValue.MarkDirty` lets a session re-send everything,
  and `NetworkWorldLink` sends that full keyframe when a client joins so values
  excluded from the component snapshot (`[Sync][BsonIgnore]`, explicit values)
  still arrive.
  Tests: `V12.Architecture.Tests/SyncFieldBinderTests` covers schema discovery,
  change-only publishing, the fixed-tick hook, remote write-back with no echo
  through a property setter, and explicit values binding alongside fields.

- `tools/sync-v12.ps1`: one command that runs `vcsdk sync --dev` (which already
  auto-discovers every root-level `Finite.V12.*` module, so a new package needs
  no SDK edit) and then installs any assembly a renderer slot is missing into
  every installed renderer. Supports `-DryRun`, `-Force`, `-Renderer` and
  `-SkipSync`. The matching `tools/install-v12-packages.ps1` extracts the
  runtime `Finite.V12.*` packages from the Purr feed and fills gaps only, so a
  fresh renderer export is never downgraded. Authoring-only packages
  (`Finite.V12.Editor`, `Finite.V12.Sdk`, `V12.MCP.*`) are excluded.
- This closes the failure mode where `vcsdk build -r novav2` copied a renderer
  that was missing `V12.Voxel.dll`; the gamepak resolved but its planet
  component did not, producing the "No VoxelPlanetComponent in the scene"
  error. `tools/install-novav2-renderer.ps1` now also installs missing packages
  and runs the dependency audit with `-IncludePackages`.

- `tools/check-v12-deps.ps1`: audits an installed renderer or exported game
  folder against the real `V12.*.dll` set from a build output. It reports
  missing, stale and extra assemblies, optionally lists the newest
  `Finite.V12.*` packages, and is the generic replacement for hardcoded
  Gravity/Physics checks. `tools/install-novav2-renderer.ps1` now runs this
  audit after export, so a new engine module (first case: `V12.Voxel`) cannot
  be silently absent from `~/.purr/renderers/<id>/<rid>`.
- Documented the renderer-slot workflow in `Docs/VOXEL.md`,
  `Docs/WORKING_ON_V12.md` and the Voxel Planet sample: `vcsdk sync --dev`
  updates the NuGet feed, `vcsdk build -r <id>` copies the installed renderer,
  and only `tools/install-novav2-renderer.ps1` refreshes the slot. A missing
  `V12.Voxel.dll` there is the "No VoxelPlanetComponent in the scene" failure.

- Render interpolation for high-refresh displays. `GameRoot.RenderInterpolation`
  (off by default, on in NovaV2) makes capture read
  `Element.RenderWorldTransform`, which slerps position/rotation/scale between
  the last two fixed-step poses using the clock's `InterpolationAlpha`. The
  world snapshots every element at the start and end of a fixed step
  (`World.BeginRenderPoseSnapshot` / `EndRenderPoseSnapshot`) after physics and
  gameplay services have written their transforms. Gameplay, physics and
  `SceneQuery` keep the exact simulated `WorldTransform`. This removes 60 Hz
  motion judder on a 144/240 Hz display for ~0.05 ms of CPU; the cost is up to
  one fixed step of visual latency. `ElementPlacement.RenderLocalMatrix` and
  `RenderWorldMatrix` are the capture-only helpers.
- `V12_FPS_LOG=1` in the NovaV2 host: opt-in per-frame telemetry with average
  and max CPU/wall time plus managed allocation per frame, printed every 120
  frames. Off by default.
- `V12-Samples/VoxelPlanet`: the terrain tool now applies once per fixed tick
  (60 Hz) with a lower per-tick strength, so digging follows the mouse instead
  of stepping at 18 Hz. The aiming ray uses the presented camera pose.

- `V12.Voxel` (`Finite.V12.Voxel`): a renderer-agnostic deformable terrain
  package. A planet is a signed-distance sphere pushed around by seeded value
  noise; brushes (`Dig`, `Fill`, `Smooth`) write sparse voxel overrides, and
  `VoxelSurfaceNets` meshes only the changed chunks into ordinary
  `IMeshRenderable` geometry. Chunk grids are cached and updated in place, so a
  brush pass costs 8 chunks in ~0.6-0.9 ms, and `VoxelPlanetComponent` rebuilds
  dirty chunks nearest-first under a 4 ms per-tick budget while keeping the
  previous mesh visible. Includes `TryRaycast`, `TryUseTool`,
  `ApplyWorldBrush`, depth-based vertex-colour strata, deterministic
  cross-chunk seams, and `Docs/VOXEL.md`.
- `V12.Voxel.Tests`: headless geometry invariants for the mesher - outward
  winding, no open edges or duplicated seam triangles across chunks, brush
  carving, and deterministic re-meshing.
- `V12-Samples/VoxelPlanet`: a fly-camera voxel planet you can dig, fill and
  smooth, with a pre-carved crater, a Paper HUD and a live remesh-time readout.
- `IMeshRenderable.MeshColors` plus `RenderableSnapshot.MeshColors`: an optional
  per-vertex RGBA stream for procedural and baked geometry (terrain strata, baked
  AO). `MaterialDesc.VertexColors` carries the intent to the backend; NovaV2
  maps it to `VertexColorUseAsAlbedo`. Meshes that publish no colours keep the
  existing opaque-white stream, so nothing renders differently.
- NovaV2 host: references `V12.Voxel` alongside `V12.Physics`/`V12.Gravity` so a
  gamepak's optional package resolves from the host load context.

- `V12.Gravity` patched-conic frames: `GravitySourceComponent.SphereOfInfluence`
  and `GravitySource.SphereOfInfluence` let a gravity field pick the smallest
  containing frame instead of summing every point mass. Inside that frame only
  the local body acts; outside every frame only roots (`SOI == 0`) act.
  `GravitySources.SampleAcceleration` is shared by `GravityField` and the Bepu
  integrator, so telemetry, cameras and physics choose the same body. Fields
  that author no SOIs keep the old all-source sum.
- `V12-Samples/SpaceFlight`: rescaled the system to a big-world layout (Earth
  420,000 units, Moon 115,000, Jupiter 1,800,000) with surface gravity from the
  real planets, authored spheres of influence that nest Moon inside Earth, and
  patched-conic gravity so a kinematic primary's un-cancelled pull cannot drag
  the ship out of its local orbit. Orbit rings and the live conic tube now scale
  with the scene instead of using the old 10,000-unit constants.

- `Docs/RENDERER_CHECKLIST.md`: acceptance checklist for a custom renderer. It
  splits the requirements into the mandatory `V12.Rendering.IRenderer` contract
  (frame leases, validated handles, device epochs, resource dependencies, views,
  draw items, threading, failure policy), normal scene parity, and optional
  capability-gated features. It also covers host wiring with
  `RenderFrameProducer`, the acceptance tests to run, and the common reasons a
  backend is rejected. The checklist is linked from `Docs/README.md`,
  `RendererContract.md` and `BUILDING_A_RENDERER.md`.
- Android/mobile pak loading from the app package. `V12PakReader`,
  `V12PakLoader` (`LoadFromStream`) and `GameRoot.LoadPak` accept a stream-backed
  pak, keyed in the extraction cache by a sampled length/head/tail hash, so an
  archive embedded in `res://` is unpacked straight to the cache instead of
  being copied out first. NovaV2 adds `GodotPakStream`, discovers
  `res://<name>.v12pak` and `res://*.v12pak`, extracts mobile paks into
  `user://v12paks`, and skips pak native probing on Android/iOS because the
  platform will not load libraries from app-writable storage (those belong in
  the APK's `lib/<abi>/`). The Android export preset enables Gradle (required
  for .NET) and includes `*.v12pak`. The step-by-step setup, signing and
  troubleshooting guide is [`BUILDING_FOR_ANDROID.md`](BUILDING_FOR_ANDROID.md).
- `InputActionMap.BindDeltaAxis`: unbounded delta axes for mouse and touch
  travel. Normal axes stay clamped to `[-1, 1]` for sticks and key pairs, while
  a delta axis keeps the host's raw pixel movement. This fixes mouse look that
  was being silently capped to one pixel-equivalent per fixed tick.
- `LocomotionComponent.UseExternalVelocity`: lets a custom controller own
  `LocomotionComponent.Velocity` and keeps the legacy named-action
  `LocomotionSystem` from zeroing it. Needed by gamepaks whose host does not
  register the demo `move_*` actions.
- `V12.Basic.Player.PlayerMotorComponent` and `MovementEnvelope`: the shared
  desktop/XR player motor. It drives a dynamic capsule through
  `LocomotionComponent`, keeps a floor rig named `Player` above a separate
  `PlayerBody`, handles room-scale head offsets and rig yaw, supports desktop
  camera and XR sticks/turn, and shapes input speed with an ADSR envelope
  (`Attack`, `Decay`, `Sustain`, `Release`) for movement with weight. It exposes
  `ExternalVelocity` for carriers, `ResetRequested` for game-level resets, and
  `IsXr` / `Head` / `LeftHand` / `Body` for sample-specific HUDs.
- `V12.Basic.Grabbing`: reusable `GrabberComponent` and `GrabbableComponent`.
  The grabber supports a desktop camera ray and both XR hands, keeps held bodies
  dynamic (velocity-driven toward the hand/aim point), restores gravity on
  release, throws with hand velocity, and releases after a blocked-body leash.
  XR grab state uses the trigger/grip click edges so a held squeeze survives the
  fixed-step clearing of host-frame analog axes. The legacy `PickupSystem` yields
  to it when present.
- `V12-Samples/PhysicsPlayground`: a physics yard with static level geometry, a
  dynamic player capsule, a rotated ramp, a continuous kinematic platform,
  trigger volumes, mass-varied grabbable props and a throw-scoring bin. Runs
  flat and in XR with a desktop HUD and a world-space wrist panel for the
  headset. The floor rig and capsule body are separate elements, and the capsule
  follows the tracked head so it sits under the player rather than the
  play-space centre.
- `Docs/PEER_HOSTING_AND_AUTHORITY.md`: implementation plan for peer-hosted
  worlds and regions without a full simulation mesh. It defines per-entity
  `Host`/`Owner`/`Client`/`Shared` authority, authority epochs, owner avatars
  and held objects, gateway-first clients, a reliable structural operation log,
  and freeze/snapshot/resume host handoff to friends, homeservers, and compute
  nodes. The document maps each change onto the current `WorldSession`,
  `DirtyTracker`, `NetworkWorldLink`, `WorldSync`, and `SyncValue` code and
  sequences the work into local-first phases.
- Double-precision floating origin for worlds. `WorldOffset`, `World.Origin`,
  `World.GlobalPositionOf` and `World.RebaseOrigin` keep a local float bubble
  and a global double offset; `IFloatingOriginAware` lets components move
  cached world-space state with the bubble. `PhysicsBodyComponent` shifts its
  backend body, and `FloatingOriginComponent` re-centres the world around an
  anchor every 2,000 units. `V12-Samples/SpaceFlight` puts one on the ship, so
  the renderer and BEPU see local coordinates while telemetry and MCP report
  the continuous global position. `SceneIntrospection` exposes the world
  `origin` and per-element `globalPosition`; MCP `get_element`/`find_elements`
  show both. Saves and network sync do not carry the origin yet, and real-scale
  surfaces still need camera-relative terrain chunks.
- Live scene introspection (`V12.Core.Introspection`). `GameRoot.Introspection`
  exposes `CaptureSnapshot()` (a flat, parent-linked read of every loaded world
  and its component properties) and an `Enqueue`/`DrainCommands` queue that
  applies scene edits at the tick boundary. Mutations route through
  `World.AddElement`, `IWorldElement.AddComponent` and `LocalTransform`, so
  `DirtyTracker` and replication still see them. Writes to a
  `WorldAuthority.Remote` world are rejected. Commands are idempotent by
  `RequestId`, carry `Actor` for attribution, return the previous value or
  transform for undo, and are kept in a bounded journal
  (`RecentJournal`) that doubles as a replay script on the fixed-step clock.
  Synthetic input (`SceneOp.SendInput`) is tagged `Meta["source"]="introspection"`.
  `WorldMLSerializer.IsExcludedProperty` is now public so live reads use the
  same "authoritative state" definition as saves (mesh/material payloads are
  never serialized into a snapshot).
  Commands drain at the start of `GameRoot.FixedUpdate`, and from `GameRoot.Update`
  while the simulation is paused, so a paused clock does not block editing.
- `SceneIntrospection.RequestSnapshotAsync` answers snapshots on the tick thread,
  so any number of threads can read and write at once without touching live
  components. `CaptureSnapshot` stays the tick-thread fast path.
  `ElementSnapshot.Depth` was added so reads can be depth-limited.
- The module system is a first-class engine feature (see `Docs/MODULES.md`):
  `IV12Module` plus `ModuleContext` (root, command line, assembly/module paths,
  per-module data directory under local app data, logger), dependency ordering
  with missing-dependency and cycle rejection, per-module `ModuleInfo`
  diagnostics and `GameRoot.Modules.Describe()`, and one host entry point,
  `GameRoot.Modules.EnableFromArgs(args, baseDir)`, handling `--modules [dir]`,
  `--module <dll>` and `--no-modules`. Assemblies load through
  `GamepackLoader.AssemblyLoader` so they share the engine's load context, are
  skipped when already present by name (a modules folder may also hold
  dependencies), and dispose in reverse start order from `GameRoot.Shutdown`.
  Nothing loads by default. Modules are the trusted-code half of mods; content
  and components stay in game paks. Module state is exposed at
  `GET /v1/modules` and the `list_modules` MCP tool.
- Mod paks: a `.v12pak` with `module.json` at the root is a mod. `IModHost` and
  `PakModHost` (in `V12.Pak`) validate `apiVersion` and dependencies, load the
  pak through the normal pipeline (worlds, assets, scripts, DLLs), start any
  gamepaks it contributed, and feed its assemblies to `ModuleHost` so
  `IV12Module` code starts as well. `--mods`, `--mod <pak>`, `--disable-mod <id>`
  and `--no-mods`; disabled ids persist in
  `%LOCALAPPDATA%/V12/<exe>/mods.json`. `vcsdk pack` stages `module.json`
  automatically, so one command builds content paks and mods. Mod state is
  exposed at `GET /v1/mods` and the `list_mods` MCP tool. See
  `Docs/MODULES.md`.
- `V12.MCP.Probe`, a loadable probe module for the introspection surface:
  loopback HTTP with `GET /v1/health|worlds|snapshot|journal|receipts/{id}` and
  `POST /v1/commands`, bearer-token auth, `--mcp-readonly`, ephemeral ports, and
  a per-process handshake file at `%TEMP%/v12-mcp/probe-<pid>.json`. It uses a
  `TcpListener`-based HTTP/1.1 server instead of `HttpListener` (needs a URL ACL
  on Windows when non-elevated) or Kestrel (needs the ASP.NET shared framework
  a Godot game does not ship). NovaV2 loads it with `--mcp` from `modules/`, or
  any module with `--module <path>`. The probe also serves `GET /v1/element/{id}`
  and an `active` filter on `/v1/snapshot`.
- `V12.MCP`, a stdio MCP server over the probe. Read tools: `probe_status`,
  `list_worlds`, `get_tree`, `get_element`, `find_elements`, `get_journal`,
  `get_receipt`. Write tools: `set_transform`, `set_active`, `set_property`,
  `spawn_element`, `despawn_element`, `attach_component`, `detach_component`,
  `send_input`, `set_simulation`. It never references `V12-Engine`; it is a JSON
  adapter configured with `V12_MCP_URL` and `V12_MCP_TOKEN`, so engine DTO
  changes do not force a tool rebuild. See `Docs/MCP.md`.
- `IPhysicsTriggerEvents` and real Bepu statics. `PhysicsBodyType.Static` now
  creates a `Simulation.Statics` collidable instead of an immovable kinematic
  body, and trigger colliders suppress contact response and raise
  `TriggerEnter`/`TriggerExit` from the game thread after a step. Overlap is
  tested against broadphase bounds, so keep trigger volumes simple.
- `PhysicsBodyDesc.Mesh` carries the triangle payload for
  `MeshShape.Custom` colliders. `PhysicsLocomotionSystem` supplies the element's
  `MeshComponent` (or another mesh renderable), so a custom collider is no
  longer silently replaced by a box. Custom-mesh inertia stays a box
  approximation.
- NovaV2 hot reload for `--game` project folders. `--hot-reload` compiles the
  project's C# sources into a collectible assembly before the first world parse,
  watches scripts and the WorldML file, swaps the live gamepak generation, and
  replaces the world tree on save. Old components receive `OnDetach`, local-only
  rigs are recreated, and the XR service cache is invalidated.
  Added `ComponentTypeResolver`, `WorldContentSwap`,
  `IV12GamepackLifecycle`, `GamepackLoader.StopAll`/`RemoveFromAssembly`,
  collectible script unload/link cleanup, and the `run-*.ps1 -HotReload` flow.
  See `Docs/HOT_RELOAD_NOVAV2.md`.
- NovaV2 `--game` now takes precedence over the pak resolved beside the
  executable. Previously an exported build (`MyGame.exe` + `MyGame.v12pak`) that
  was launched with `--game` loaded the pak afterwards and selected its world,
  so `--hot-reload` watched and reloaded a world that was not being rendered.
- WorldML list authoring: `List<string>` properties accept one attribute
  (`Tabs="Controls,Data,About"`) or a text block, and object lists accept child
  items whose attributes map to the item's properties, including nested lists:
  `<Columns><Item Header="Signal" Flex="2" /></Columns>` and
  `<Rows><Item><Cells><Item>x</Item></Cells></Item></Rows>`. Tabs, table,
  dropdown and tree data can now be declared in the world file instead of a
  controller.
- Named UI actions: `ButtonComponent`, `ToggleComponent`, `CheckboxComponent`,
  `SliderComponent`, `TabsComponent`, `TableComponent` and
  `DropdownComponent` take an `Action` string, resolved through
  `UiActions.Register(name, handler)` (`V12.Core.UI`). A component's own
  delegate still wins, so code can override authored content.
- `V12-Samples/UiShowcase`: a NovaV2 sample that authors every UI widget in
  WorldML (HUD canvas with labels, buttons, toggle, checkbox, slider, progress
  bar, text input, tabs, table, dropdown, separators, spinner, cards, and an
  Origami property grid) plus a world-space canvas placed in the scene. A small
  controller fills list widgets and wires callbacks. See
  `V12-Samples/UiShowcase/README.md`.
- `V12.Physics` (`Finite.V12.Physics`): the Bepu 2 backend moved out of
  `V12.Basic`, plus shape-derived inertia helpers, body force/torque
  extensions, and a fixed-step `PhysicsService` that uses the engine's supplied
  delta instead of a wall clock. `V12-Engine` no longer references Bepu.
- `V12.Gravity` (`Finite.V12.Gravity`): point-gravity fields
  (`GravityField`, `GravitySource`), a `GravitySourceComponent` and
  `GravityFieldSystem`, and double-precision `OrbitalState` /
  `OrbitalMechanics` (circular and escape speed, apsis, period, and
  universal-variable two-body propagation).
- `IGravityField` and `IGravityFieldBackend` physics contracts, so a backend
  can apply a point field alongside uniform gravity. `Bepu` implements the
  capability; hosts that do not support it simply leave the optional interface
  unimplemented.
- `IPhysicsBody.Mass`, `IPhysicsBody.GravityScale`, `AddImpulse` and
  `AddAngularImpulse`, with default implementations so existing backends keep
  compiling. `PhysicsBodyComponent` exposes `AddImpulse`,
  `AddAngularImpulse` and `BodyMass`.
- `V12-Samples/SpaceFlight`: a NovaV2 gamepak that shows a dynamic ship in a
  local orbit around Earth inside a compact solar system. It builds its scene
  in the gamepak, copies itself into `NovaV2.Host/gamepaks`, and prints live
  orbital elements from `V12.Gravity.OrbitalState`. Controls: `[`/`]` change
  the simulation time scale (0.25x to 8x), `B`/`N` apply prograde/retrograde
  impulses, `C` toggles orbit/chase camera, `T` cycles the attitude mode,
  `WASD` rotates the ship, `Space` is a held nose thrust, the arrow keys pan
  and tilt the chase camera around the ship, `Q`/`E` zoom, and `R` resets the
  ship to a fresh circular orbit around Earth's current position.
- SpaceFlight audio: `Assets/spaceflight.mp3` autoplays as a quiet looped music
  source on the `Music` bus at volume 0.12, and
  `Assets/benvibrant-thruster-loop-562715.mp3` loops while `Space` is held. Both
  use `AudioSourceComponent` with `SpatialBlend = 0` so the far chase/orbit
  cameras still hear them; `SpaceFlightInputComponent.ThrustAudio` starts and
  stops the thruster on the thrust edge.
- `OrbitPathMesh` in the sample: a live predicted orbit tube generated from
  `OrbitalState`, so a burn bends the visible path into the new ellipse. It
  selects the local `GravitySourceComponent` by sphere-of-influence containment
  and builds the conic around that body's position and `Mu`, subtracting the
  body's own track velocity. The tube radius is constant now; scaling it with
  semi-major axis made the line visibly grow after every burn. It hides when
  the state becomes unbound.
- `ProgradeAttitudeComponent` in the sample: a kinematic flight-assist attitude
  hold with Prograde, Retrograde, TidalLock and Free modes (`T` cycles). The
  ship now turns to follow the orbit instead of staying inertially fixed. This
  is a flight assist, not an RCS torque simulation. `ManualRotate` lets `WASD` drop
  the hold into `Free` and turn the hull directly, and `ThrustPlumeComponent`
  scales the exhaust cone while `Space` applies a held nose impulse.
- `NavballComponent` and `NavballCurveMesh` in the sample: a ship-relative
  navball fixed in the lower-right corner. The bone cross is the orbital
  horizon and vertical, projected as screen-space ribbons rather than a
  physical globe; cyan/red rings mark prograde/retrograde. Because the centre
  is the nose, the camera can orbit freely without moving the horizon. Marker
  containers hide by moving behind the camera and clearing every child's
  `Active` flag, since parent-only visibility does not stop child renderers.
- `OrbitCameraComponent` now has `Orbit` and `Follow` modes. Follow captures a
  base direction when the mode is entered, converts it to a world yaw/pitch,
  and then uses a plain spherical orbit around the ship. The camera always
  looks at the ship; Up/Down tilt under/over it, Left/Right orbit around it,
  and `Q`/`E` zoom. Neither the ship's changing velocity nor the gravity field
  rotates the camera. The planet-orbit view targets the locally dominant body
  and scales its radius/height from that body's surface radius, so it frames
  Mars or Luna instead of always framing Earth.
- Camera pan/tilt, zoom, cinematic planet-orbit rotation and manual `WASD`
  rotation now consume real frame time. The engine runs several fixed steps per
  rendered frame under time warp, so applying input every fixed step made those
  controls and the camera speed up with the warp level. `Space` thrust still
  uses simulation time because it is a physical force.
- `FixedStepClock.MaxStepsPerFrame` is held at 8 in the sample. Raising the
  budget with the warp level (`scale * 2`) made 128x run hundreds of physics
  steps in one frame and tank the perceived FPS.
- The sample ship now loads `Assets/rocket.glb` through `ModelInstance`, with
  the GLB's Y-up hull rotated onto local -Z and scaled to the collider. The
  gamepak build copies `Assets` beside the assembly and
  `SpaceFlightGamepack.Initialize` registers a `V12AssetResolver` for the
  folder-loaded dev host, so models and the skybox resolve in both dev and
  packaged runs.
- The sample is now a compact solar system: a textured Sun at the origin, then
  Mercury, Venus, Earth, Mars, Jupiter, Saturn, Uranus and Neptune in order.
  Every planet starts on the +X line and orbits the Sun with its own angular
  rate; the orbit rings make the order visible. Earth carries a 1,500-unit Moon
  orbit. `PlanetOrbitComponent` now supports a moving centre element, so the
  Moon follows Earth while Earth follows the Sun, and exposes its analytic
  `LinearVelocity` for relative orbits.
- `GravityBodySet` now uses the smallest containing sphere of influence, with
  a strongest-root fallback outside every SOI. The orbit path, telemetry,
  navball and cinematic camera all lock to that body. The Moon, Mars and the
  outer planets therefore take over as soon as the ship enters their SOI
  instead of Earth winning from a distance. Planets keep solid sphere colliders
  and the ship is a normal dynamic body; there is no scripted crash, impact
  skin, kinematic handoff or re-parking component. The ship mass is derived
  from the collider volume and a hull density (about 12.2 t for the 28x26x42
  hull) instead of the symbolic 12 kg, so contact responses have real inertia.
  `PlanetRingMesh` is a flat annulus for Saturn's rings. Textures live under
  `Assets/` and resolve through `v12://Assets/...`.
- `SpaceFlightInputComponent.ResetOrbit` now resets relative to Earth's current
  solar position and velocity, so `R` still produces a local Earth orbit after
  Earth has moved around the Sun.
- `V12.Gravity.PlanetProfile`: derived radius/gravity/mu profile with
  `EcoVRWorking` (2,400 km, 1g), Earth and Moon presets, circular/escape speed,
  orbital period and geostationary radius. `GravitySourceComponent.FromProfile`
  copies a profile onto a planet element.
- `OrbitalMechanics.SphereOfInfluence` for patched-conic transitions, using the
  standard `a * (m / M)^(2/5)` approximation.
- `tools/install-novav2-renderer.ps1`: exports `NovaV2.Host` into
  `~/.purr/renderers/novav2/<rid>/`, writes `renderer.json` when missing, and
  checks that `V12.Gravity.dll`/`V12.Physics.dll` made it into the export.
  `vcsdk build V12-Samples/SpaceFlight -r novav2` now produces a runnable
  `SpaceFlight.exe` + `SpaceFlight.v12pak` folder.
- `scripts/` PowerShell launch wrappers: `run-server`/`run-host`, `run-client`,
  `run-pair`, and `run-app` for sample exes, `.v12pak` files, project folders,
  and release app presets. They set the multiplayer environment for each
  child process, write logs under `logs/`, warn when an exported exe or pak is
  older than the source, and support `-UseGame` for running the current Godot
  host instead of a stale export. Desktop launches add both
  `--xr-mode off` and `--xr 0`.
- `Docs/WORLD_SESSIONS_AND_PERMISSIONS.md`: design proposal for multi-world
  sessions, focus switching, hidden-world simulation policies, per-world
  connections, fine-grained permissions (`Read`/`Write`/`Execute`/`Grab`/
  `Move`/`Rotate` plus extensions), temporary draft worlds and presentation
  orbs, and integration with the VNode and federation plan.
- `WorldSession` and `WorldManager`: multi-world session state derived from
  stored inputs (`Authority`, `HiddenPolicy`, `IsFocused`, `Pinned`,
  `PlayersConnected`), `FocusWorld`/`SelectWorld`, `ActiveWorlds` as the
  simulated set, `VisibleWorlds`, `WorldSessions`, hidden-world simulation
  rules, hosted-world player override, close semantics with confirmation and
  handoff/move callbacks, and world-scoped `FindElement`/`FindElementByUid`.
  The persistent world now has a session and `SelectWorld` is a compatibility
  alias for `FocusWorld`.
- Per-session replication primitives: `SyncChannel` with a private
  `SyncRegistry`, world/element/component-scoped `SyncValue` keys,
  `SyncNetworkBridge` overloads for a channel, `DirtyTracker.Sync`, and
  `WorldSession`-owned `NetworkCables`, `SyncChannel`, and `DirtyTracker`.
  `SyncRegistry` is now an instance type with a `Default` compatibility
  registry, and `SyncManager` is a facade over the process-wide default
  channel. Session channels are pumped from `GameRoot.FixedUpdate` only when a
  sender is attached.
- `NetworkWorldLink`: one network connection per `WorldSession`, host/client
  factories, world snapshot on connect, and application of `WorldSync`,
  `WorldElementUpdate`, `WorldDelta`, component batches, and component
  removals. A host tracks `PlayersConnected`; a client runs with
  `WorldAuthority.Remote` so it applies state without simulating locally.
  Added `HostPlayerId`, `ClientJoined`/`ClientLeft`, `CommandReceived`,
  `ServerMessage`, `SendToServer`, and `SendToClient` for game-level commands
  and targeted host-to-client messages. `NetworkHost.SendToClient` routes a
  message to one server-assigned player.
- `V12-Samples/MultiplayerDemo`: a vcsdk-packable gamepak with a host/client
  bootstrap, a host-authoritative shared cube, replicated player avatars, and
  one desktop/XR player controller. The player rig is local-only and is
  preserved across host snapshots; the shared cube streams through a scoped
  `SyncValue`; client input and XR head/hand poses travel to the host as
  commands, and the host replicates each avatar body, head, and hands as world
  elements.
- Skeletal animation module `V12.Skeletal` (`Finite.V12.Skeletal`): swappable
  `ISkeletalAnimator`/`ISkeletalBackend` and `ISkeletalAssetImporter` interfaces,
  a neutral `SkeletonAsset`, a Prowl.Motion backend and Clay importer, manager /
  player / bone-attachment / mesh-part components, and time-based seeking
  (`player.Time = t`). See `Docs/ANIMATION.md`.
- `IMouseCapture` in `V12.Rendering`, surfaced as `GameRoot.MouseCapture`.
  NovaV2 registers a Godot implementation that owns the window mouse mode, so
  gameplay can lock the pointer for relative look and release it for menus
  without referencing a windowing API.
- `V12-Samples/SkinnedCharacter`: a runnable skinned-character sample with a
  ground plane, clip selection, pause/restart and a captured-mouse orbit camera.
- `MaterialComponent.ShaderUri` plus `RenderFrameProducer` custom-material
  binding: a registered `shader://` program compiles per surface, with texture
  slots and uniforms matched by reflection name.
- `ShaderAssetLoader` for `*.v12shader` manifests; NovaV2 scans a project's
  `shaders` folder and a pak's shader assets at startup.
- Particle emitters: `ParticleItem` in the render contract,
  `RendererFeature.Particles`, snapshot capture of `ParticleEmitterComponent`,
  `RenderFrameProducer` emission, and a Godot `GPUParticles3D` backend with
  tint, size and gravity.
- Skybox loading in NovaV2: `EnvironmentComponent.Mode`/`SkyboxPath` now upload
  an equirectangular panorama instead of always falling back to a solid colour.
- Explicit render views: `RenderViewComponent` (world, camera, layer mask,
  clear mode, priority, optional target size), `FrameSnapshot.Views` with
  `RenderViewSnapshot`, one render target per view created by
  `RenderFrameProducer`, rect-aspect projections, and `PaperTextureRef` so a
  Paper viewport surface samples a render target without a CPU readback.
  NovaV2 publishes view id, rect, world and layer metadata through
  `IViewportRegistry`.
- `RenderFilterComponent` for per-element layer masks and an optional
  single-view restriction (nested 3D UI); NovaV2 isolates those with reserved
  view layer bits.
- Fixed-step simulation clock with pause, time scale, max-step catch-up,
  interpolation alpha, tick counters, and `OnFixedUpdate`.
- Seeded `DeterministicRandom` source exposed as `GameRoot.Random`, with
  `SetSimulationSeed` and `ResetSimulation`.
- `World.Id` and `WorldId` on `WorldSyncDTO`, `ElementCreateDTO`,
  `ElementUpdateDTO`, `ComponentSnapshot`, and `ComponentRemovalDTO`.
- `World.FindElementById(long)` for world-scoped element lookups.
- `TransformHandle` in `V12.Basic.Building` as a view over `LocalTransform`.
- `V12-Engine/Docs/SIMULATION_TIMING.md` and
  `V12-Engine/Docs/SYNC_VALUE_GUIDE.md`.
- World-space Paper UI: `ProwlPaperRenderer.WorldCanvasRendererFactory` now
  creates a live `PaperWorldCanvasSystem` (previously a `null` shim). Each root
  canvas with `CanvasComponent.ScreenSpace = false` is laid out into its own
  Paper surface sized in content pixels, stepped every frame, and exposed as
  `WorldCanvases.Surfaces` for hosts to bake onto world quads. World-canvas
  widgets are excluded from the screen overlay when the system is active, and
  `Surface.FeedPointer` routes canvas-local clicks to widget handlers.
  MonoGame/Pulsar is the reference host (bake, quad draw, raycast picking);
  covered by `PaperWorldCanvasTests`.
- `Docs/RENDERER_AGNOSTIC_UI.md`: proposal that moves both screen-space and
  world-space UI entirely into the engine as ordinary meshes and draw items, so
  a renderer only draws triangles, allocates textures/targets when told, and
  feeds input. World canvases become canvas-local meshes placed by
  `DrawItem.World`, with engine-side raycast picking and focus, so layout,
  clicks and keyboard routing also work headless in tests. Phased plan covers
  presentation-surface UI views, mesh world canvases, engine picking/focus,
  legacy backend removal, boundary cleanup, and an optional plain-mesh tier for
  renderers without custom shader support.
- `EnvironmentComponent.SkyEnergy` and `EnvironmentComponent.SkyboxRotation`,
  both honoured by NovaV2. `SkyEnergy` scales a skybox panorama (and the solid
  sky colour) so a dim image can be brought up without editing it, and
  `SkyboxRotation` yaws the panorama in degrees. Previously the contract carried
  a sky energy and rotation that nothing could set, and the host hardcoded
  `Energy = 1`.
- `V12-Samples/SpaceFlight` draws its nebula as an environment skybox
  (`BackgroundMode.Skybox` + `v12://Assets/skybox_space.jpg`) instead of a
  75,000-unit mesh shell, and the equirectangular panorama is extracted from the
  original GLB into `Assets/`, with the model kept in `SourceAssets/` outside
  the pak.

- Per-element simulating user (`EntityAuthorityStore`, `WorldSession.Authorities`).
  Every element has exactly one peer simulating it: the host by default, or the
  player it is delegated to. `NetworkWorldLink.AssignSimulatingUser(element,
  playerId)` applies the assignment and broadcasts `MessageType.EntityAuthority`;
  the new owner starts simulating and every other peer stops. `World.Update` now
  takes the session's ownership map and ticks a component only where its element
  is simulated, so `ScriptComponent`, `ContractComponent` and any ordinary
  component run on the peer that owns the object — the "simulating user" model,
  not a client-side copy of host simulation. A remote world still stays out of
  `ActiveWorlds`, so host physics, audio and capture do not start on a client.
  `ComponentSimulationScope` gained `Simulator` (default, tick wherever the
  element is simulated), `Replica` (tick only where the element is a replica),
  and `Everywhere` (validation/compute: tick even when this peer does not
  simulate the element). `WorldSession.LocalPlayerId` tells a client which
  player it is; a game sets it from its welcome message.
  `ScriptSystem` now also collects scripts from replica sessions, so hot reload
  and `on_action` reach a client-side script.
  Still missing, deliberately: value writes are not gated by
  `EntityAuthorityStore.CanWrite` (poses are), there is no epoch fencing or
  authority snapshot yet, and a hung-but-connected owner keeps its elements. See
  `Docs/SIMULATING_USER.md`.
- Clients can claim an element instead of waiting for the host to notice a grab.
  `NetworkWorldLink.RequestSimulatingUser` / `ReleaseSimulatingUser` send
  `MessageType.EntityAuthorityRequest`; the host grants a claim when the element
  is unowned or already the requester's (first claim wins), and ignores the rest.
- Disconnects reclaim ownership. `NetworkClient.Disconnect` sends a disconnect
  instead of closing silently, so the host no longer waits out its 15 s timeout.
  `NetworkWorldLink` then calls `EntityAuthorityStore.ReleaseAllFor(playerId)`,
  broadcasts an `EntityAuthority` per released element before raising
  `ClientLeft`, and the host resumes simulating them on the next tick.
  `PickupSystem` and `GrabberComponent` now claim on grab, re-resolve their
  physics body after the grant rebuilds it, and release on drop, replacing the
  old `ClientHeld` + `[Remote] Grab/GrabMove/Release` path (still present in
  `PhysicsBodyComponent` for compatibility, no longer used).
- Simulating-user physics. `PhysicsLocomotionSystem` now walks world sessions
  instead of `ActiveWorlds`, so a client builds bodies for a replicated world: a
  dynamic body for the elements it simulates and a kinematic follower driven by
  the element pose for everything else. It destroys and recreates the body when
  the role flips (grab/release), so a follower never keeps the dynamic body's
  inertia. A client's pose for an element it simulates now reaches the host and
  the other peers: `DirtyTracker.CanSendElement` (set from
  `WorldSession.IsSimulatedLocally`) sends only owned elements on a client, and
  the host filters `WorldElementUpdate` with `EntityAuthorityStore.CanWrite`,
  applies it, and relays it with the origin preserved so the sender is not
  echoed. Only pose fields are trusted from a client; name, description, parent
  and uid stay host-authoritative. Tests: client-owned pose reaches the host and
  a second client; an unauthorised client pose never reaches the host.

### Changed

- `GameRoot.Update` consumes debugger-requested fixed steps on the host thread
  before the real-time accumulator, so pausing and stepping do not race the
  HTTP tool. `ConfigureLogging` always attaches the bounded recent log sink.
- Element `uid` stays an optional authored identity. Runtime elements such as
  the Physics Playground's `Sun`, `Fill`, `Player`, `HudStatus` and `WorkLight`
  intentionally keep `Guid.Empty` and are addressed by `id`; the MCP snapshot
  now omits the empty value instead of printing an all-zero GUID for every loose
  prop. `SceneIntrospectionTests` pins that contract.
- The V12 render path no longer rebuilds shared work every frame. NovaV2 keeps
  one duplicated material per draw item and reapplies only its override values,
  instead of duplicating the shared Godot material per object per frame.
  `RenderFrameProducer` caches built-in material handles and override tables per
  element, `PaperUiDrawBuilder` caches UI meshes and materials by content hash,
  and the resource cache can `TouchMesh`/`TouchMaterial` a retained handle so
  eviction does not invalidate it. On the PhysicsPlayground desktop capture this
  cut the render path from about 1.8 ms and 120 KB of allocation per frame to
  about 0.4 ms and 60 KB before the UI cache, and the UI cache removes the
  remaining per-frame mesh rebuild for a static HUD.
- NovaV2 enables fixed foveated rendering (level 3, dynamic) on mobile XR
  runtimes. Quest-class headsets are fill-rate bound at panel resolution; a
  runtime without the extension logs that foveation is unavailable and keeps the
  session running.
- `WorldSession.SimulateReplicaComponents` is now `SimulateRemoteWorld`, because
  it gates the whole client-side tick pass for a remote world (owned elements and
  replica-only components), not just components.

- `SyncValue<T>` versions are a last-write-wins stamp instead of a bare counter:
  `(hybridClock << 16) | writerId`. The wire size is unchanged (one `uint64`),
  but comparison now orders by `(clock, writer)` where the clock is UTC
  milliseconds bumped to stay monotonic per value. This is what lets two peers
  write the same value and still converge; the old scheme made any two active
  writers reject each other forever. `SyncChannel.WriterId` supplies the 16-bit
  identity, the host uses its server-assigned player id, and `TryApplyRemote`
  remembers the exact accepted stamp so a duplicate cannot re-apply.
  `SyncValue<T>.PackVersion` / `ClockOf` / `WriterOf` expose the layout.
- `NetworkWorldLink` forwards a client's `SyncBatch` to every other peer by
  default (new `RelayRemoteValueWrites`, default `true`). A client write now
  reaches the host and the rest of the session without a round trip; conflicts
  resolve on the version stamp. The host still applies the batch through
  `SyncNetworkBridge` and `NetworkHost.BroadcastMessage` still skips the origin.
  This is the transport half of `docs/PEER_HOSTING_AND_AUTHORITY.md` §5: it does
  not yet ask whether the sender may write that value, so treat it as
  trusted-session behaviour until the `CanWrite` gate lands.

- NovaV2 XR now publishes `xr_<side>_trigger` and `xr_<side>_grip` every frame,
  not only when the analog value changes. `InputActionMap` clears host-frame name
  axes at the end of each fixed step, so a change-only trigger would look held
  for one tick and released immediately after.
- Inactive UI elements are now skipped by `UIFrame` capture and world-canvas
  placement. This lets a host swap a screen-space HUD for a wrist/world canvas
  by toggling `Active` instead of destroying the UI tree, and makes inactive
  hand/wrist panels disappear with their parent.
- Paper's spatial shaders no longer declare `world_vertex_coords`. Brush,
  scissor and text sampling are authored in canvas pixel space, so a world
  canvas was being sampled in metres and looked affinely warped when rotated.
- Paper now has dedicated world-canvas shaders (`shader://v12.paper/world`,
  `world-text`) and an opt-in flat HUD variant (`shader://v12.paper/world-flat`)
  selected with `CanvasComponent.WorldShader = "flat"`. The flat variant keeps
  the font SDF but skips pixel-space brush and scissor masks, which is the right
  fit for wrist panels and small world HUDs viewed at steep angles.
- `WorldCanvasSnapshot.Create` normalizes the transform's row-vector axes
  instead of its columns. A scaled and rotated world canvas was being sheared by
  the old column normalization, which is what produced the corner-warp look on
  the wrist panel. `V12.Architecture.Tests/WorldCanvasTransformTests` guards the
  orthonormal basis.
- `V12-Samples/PhysicsPlayground` rotates the tracked room-scale walking delta
  by the rig yaw before applying it to the body. Physical forward now follows the
  direction the rig is facing after a turn, instead of staying on the old world
  axis.
- `V12-Samples/PhysicsPlayground` folds the moving platform's velocity into the
  player's locomotion target while standing on it. The dynamic capsule is carried
  at platform speed instead of being overwritten to zero each tick, and the
  carry is no longer compounded into a launch velocity.
- `V12-Samples/HelloXR` uses the XR trigger click edge for grab held state, so
  the box stays in hand instead of grabbing and releasing on the first fixed
  tick. The analog trigger remains the threshold fallback.
- `PlayerMotorComponent` XR smooth turn now uses a 0.22 right-stick deadzone and
  scales the remaining travel, so controller rest noise cannot yaw the rig on
  its own.
- `V12-Samples/MultiplayerDemo` uses `V12.Basic.Player.MovementEnvelope` for its
  deterministic movement step. The client samples the envelope per fixed step,
  carries it in `PlayerInputCommand.Envelope`, stores it in pending inputs for
  replay, and the host applies the same value in `ComputeStep`. XR applies the
  envelope to the local rig movement.
- NovaV2 re-applies the player transform to the OpenXR origin after the V12 tick
  and before rendering. The hand meshes and the headset camera now share one
  player pose for the frame instead of the hands leading the view by one tick.
- `V12-Samples/MultiplayerDemo`: desktop clients now predict their own movement
  locally and reconcile against host state instead of waiting for the input round
  trip. `PlayerInputCommand` carries a sequence and fixed-step delta, the host
  applies one deterministic step per command to the client's avatar, and
  `PlayerStateAck` echoes the last processed sequence plus the authoritative
  transform. The client drops acknowledged inputs and replays pending ones from
  the host transform. XR keeps its client-owned rig pose path.
- `vcsdk build -r <id>` prefers an installed renderer whose folder name matches
  the requested id over a legacy install whose `renderer.json` merely claims
  that id. `~/.purr/renderers/nova` still declares `id: novav2` and sorted ahead
  of the fresh `novav2` export, so packages silently shipped the stale host.
- `tools/install-novav2-renderer.ps1` finishes when Godot returns a nonzero
  exit code but still produced the host executable. Godot reports warnings as
  exit 1 after a complete export, which previously aborted the script before
  it wrote `renderer.json`.
- `NovaV2InputHandler` keeps publishing relative mouse look while the pointer
  is captured even if a screen-space UI still reports pointer or keyboard
  capture. A hidden cursor cannot own a hover, so the stale flags were dropping
  look frames. Menus release capture before they use the pointer.
- `V12-Samples/SpaceFlight` camera and attitude controls: entering the chase
  camera captures the pointer (either `C` or a mouse button from the cinematic
  orbit view) so mouse look works immediately, and returning to the orbit view
  releases it. The mouse wheel zooms the chase camera or the cinematic orbit
  view, and `Q`/`E` now roll the hull instead of zooming. Mouse look reads the
  host's raw relative travel directly instead of through an `InputActionMap`
  axis, whose [-1, 1] clamp collapsed a real sweep into a single tiny step;
  `SpaceFlightInputComponent` now registers as an `IInputHandler` for that.
  Pitch follows the screen direction (mouse up looks up).
  The component logs whether capture is available and when it is captured or
  released, which makes a host without `IMouseCapture` obvious.
  `ProgradeAttitudeComponent.ManualRotate` takes a roll input, and
  `OrbitCameraComponent` gains `LookFollow`, `ZoomFollow` and `ZoomOrbit`. The minor planets are scaled 4x through
  `MinorPlanetScale` so they read as worlds instead of dots, and planet
  materials default to lit so the Sun stays the only unlit body.
- `GravityFieldSystem` caches gravity source discovery. The full tree walk now
  runs only on world structure changes or a slow 0.25 s rescan; every fixed tick
  reads positions from the cached `GravitySourceComponent`s instead of walking
  every element in every ticking world.
- Rewrite `COMMERCIAL-EXCEPTION.md` as a complete licensing document at version
  1.0. It now defines the terms it relies on (`Covered Work`, `Studio`, `Net
  Revenue`, `Calendar Year`), states the relationship to the AGPL instead of
  implying a restriction the license does not allow, and separates the two
  products the exception actually offers: free use under the AGPL below the
  revenue threshold, and a closed-source grant from the Indie tier upwards.
  Adds the four-tier fee table (Free under $1,000, Indie $200, Studio $500,
  Enterprise 1% with a $2,000 minimum), per-studio aggregation across all
  titles with an anti-splitting rule, a net-of-fees-and-taxes revenue basis,
  pro-rata billing with a 90-day grace period when a studio crosses a band,
  the two-consecutive-year rule for returning to the Free tier, annual
  declaration and audit terms, termination and cure, an explicit out-of-scope
  section naming `Contract` and `ObjektRT` as MIT, a contribution relicensing
  clause, and a FAQ. Syncs the `readme.md` license section to the same table.
- Add a root `CONTRIBUTING.md`. It carries the contribution license grant from
  Section 14 of the commercial exception, the submodule workflow, the build and
  architecture-test commands, the changelog rules, and the commit message style.
  Without that grant Finite could not relicense contributed code, which would
  make the paid tiers impossible to sell.
- Add the short commercial exception notice to `V12-Engine`, `V12.Basic`, and
  `V12.Monogame`. Those three ship an AGPL `LICENCE` but had no copy of the
  exception, so a clone of one of them on its own had no path to a paid license.
- Kinematic bodies can now be driven as continuous motion.
  `PhysicsBodyComponent.ContinuousKinematicMotion` makes
  `PhysicsLocomotionSystem` publish `delta / deltaTime` as the body's velocity
  and let the backend integrate the pose, so contacts solve against the surface
  speed a rider actually sees. `IPhysicsBackend` gained a
  `MoveKinematic(body, delta, deltaTime)` overload for that path (defaulted to
  the old two-argument call so existing backends keep compiling); Bepu sets the
  velocity and does not write the pose, because Bepu always integrates kinematic
  velocities. The SpaceFlight planets opt in. Teleport and collide-and-slide
  motion (XR player, grabbed props) keeps the old `MoveKinematic(body, delta)`
  path. Before this, a planet was a stationary wall to friction, so a landed
  ship was dragged toward world zero and scraped off the surface instead of
  riding with the planet.
- `V12.Basic` now references `V12.Physics` and `V12.Gravity`. `BasicRegistry`
  registers the gravity field before the physics service so the field is
  current for the tick. The packed `Finite.V12.Basic` declares both as package
  dependencies.
- `vcsdk sync` now packs `Finite.V12.Physics` and `Finite.V12.Gravity` before
  `Finite.V12.Basic`. `sync --list` reports both, and the SDK README documents
  them in the feed and in the Basic bundle.
- `IPhysicsBody.AddForce` and `AddTorque` are now continuous force/torque
  values applied over the next step. Use `AddImpulse` and `AddAngularImpulse`
  for instantaneous changes; the player jump uses the impulse path.
- Physics stepping now follows the engine's fixed clock. `GameRoot.TimeScale`
  runs more fixed steps and therefore speeds up physics; the old stopwatch
  accumulator in the Bepu backend is gone.
- `PhysicsBodyComponent.SyncLocomotionVelocity` lets a dynamic body keep its
  physics velocity when a `LocomotionComponent` is also present. Vessels and
  scripted flight can opt out of the XZ stomp instead of removing the controller.
- `RaycastHit.Body` is nullable. A ray can hit static geometry, which has no
  `IPhysicsBody`; callers that already null-checked are unaffected.
- The NovaV2 host no longer builds its demo world and UI overlay when the
  default `gamepaks` folder contains an assembly. A gamepak gets a clean scene;
  pass `--views-demo 1` to force the demo back.
- `NovaV2.Host/project.godot` no longer defaults the editor run to the old
  `ControllerDemo` folder, so the gamepaks folder is the normal dev loop.
- NovaV2 accepts `--xr-mode off` as the desktop-test spelling for `--xr off`.
  The SpaceFlight sample keeps `FixedStepClock.MaxStepsPerFrame` at 8 so high
  time scales cannot run an unbounded number of physics steps per frame.
- NovaV2 XR is opt-in at runtime instead of a process relaunch. The host
  creates the XR rig by default (`NovaV2RuntimeOptions.EnableXR = true`) but
  never initialises OpenXR or flags the viewport until XR is requested.
  `NovaV2RuntimeOptions.StartXR`, `--xr on` or a manifest `"Xr": true` start it
  in the current process; `NovaV2Runtime.EnableXR()`, `DisableXR()` and
  `ToggleXR()` switch it during gameplay, and `--xr off` omits the rig
  entirely. A device with no OpenXR runtime (an Android phone, a desktop with
  no headset) logs the failed start once and keeps rendering flat; nothing
  polls in the background, so a later `EnableXR()` call is what retries.
  `project.godot` now enables the OpenXR module at startup because Vulkan needs
  the instance extensions before the scene loads; that only makes the runtime
  available and does not put the game into XR. The `--xr-mode on` relaunch and
  the `V12_XR_RELAUNCHED`/`--xr-relaunched` bookkeeping are gone.
- `SyncRegistry` is now an instance class with a `Default` compatibility
  registry. `SyncValue<T>` registers in `SyncRegistry.Default`, while a
  session-owned `SyncChannel` keeps a separate registry. `SyncManager` remains
  a static facade over `SyncChannel.Default` for code that has no session.
- `GameRoot.Update(deltaTime)` now feeds a fixed-step accumulator. Gameplay
  receives a constant delta, and one rendered frame can run zero or more fixed
  steps.
- `CameraComponent` moved from `V12.Basic.Components` to
  `V12.Components` in `V12-Engine/Components`.
- WorldML now writes `<LocalTransform>` blocks instead of TransformComponent.
- WorldML rotation is authored as three-value XYZ degrees. Legacy four-value
  quaternions are still read.
- `SyncValue<T>` and delegate members are ignored by the BSON component path
  through a serialization convention. `[BsonIgnore]` is no longer required on
  those properties.
- `WorldSyncHandler` prefers wire `WorldId` before the legacy name and global
  scan.
- `V12PakLoader` now counts disabled DLL, C#, and Contract gamepaks in
  `SkippedGamepaks`.
- `ViewportComponent` is now presentation only (`ViewId`, background, active).
  A new `RenderViewComponent` owns the camera, world, layer mask, clear mode
  and priority. Scene renderables carry `WorldId`/`LayerMask` plus an optional
  `ViewId` restriction instead of being owned by a viewport.
- `DrawItem` carries `WorldId`, `LayerMask` and `ViewId` instead of
  `ViewportId`. NovaV2 isolates worlds with reserved layer bits, renders one
  target per explicit view, and supports the same world in several views.
- `SceneQuery` picks by world id and layer mask, using the view camera for
  unprojection instead of filtering geometry by viewport ownership.
- The auto-registered `UIBuilder` root canvas now defaults to
  `ScreenSpace = true`. It is a free-standing screen UI root, and the old
  `false` default would bake a stray empty world quad at the origin once
  world-space Paper surfaces are enabled.
- Screen-space UI is now engine-owned (renderer-agnostic UI, Phase 1).
  `RenderFrameProducer` declares the UI view itself (`RenderViewIds.ScreenUi`),
  creates and resizes its target when the host selects
  `UiTargetPolicy.OwnTarget`, and names the surface to present in
  `RenderFrame.PresentTarget` (`null` = the host's presentation surface).
  `UiFrameContext` is now `(Captured, Screen, Width, Height)`; hosts no longer
  create, name, resize or destroy UI targets. NovaV2 passes its captured UI
  model and laid-out Paper frame, then presents the target the frame names.
  Covered by `UiFrameProducerTests`; the design is in
  `RENDERER_AGNOSTIC_UI.md`.
- World-space Paper UI is now engine-emitted (renderer-agnostic UI, Phase 2).
  `GameRoot.CaptureFrame` records `FrameSnapshot.Canvases` (`WorldCanvasSnapshot`:
  element id, world id, pixel size, placement without scale, size in metres,
  priority, interactive). `RenderFrameProducer` lays out each canvas headlessly
  with `PaperWorldCanvasSystem` and emits it as ordinary scene meshes through
  `PaperUiDrawBuilder.AppendWorld`: canvas-pixel vertices, `DrawItem.World` =
  pixel-to-metre scale × canvas placement, `ViewId = 0`, the canvas `WorldId`
  and the scene layer, depth-tested but not depth-written. No render target,
  view or renderer code is involved, and `CanvasComponent` gains `Priority` and
  `Interactive`. Covered by `UiFrameProducerTests`.
- Engine-side world-UI input (renderer-agnostic UI, Phase 3).
  `WorldUiPicking` raycasts the captured camera against canvas planes and maps
  hits to canvas pixels; `WorldUiInput` (registered with `InputService`, owned
  by `RenderFrameProducer` when an input service is supplied) feeds every
  surface each frame, focuses the canvas under a left click, routes keys and
  text to the focused canvas, clears focus on Esc or an empty click, and sets
  `UiCapturesPointer`/`UiCapturesKeyboard` for gameplay. `PaperSurfaceInput`
  holds the engine-side key/text mapping. `PaperInputHandler` now decides
  consumption from its own Paper instance so a world canvas owning the pointer
  does not make the screen layer swallow its events. Loopback is headless;
  covered by `WorldUiPickingTests`, `WorldUiInputTests`, and
  `UiFrameProducerTests`.
- `Docs/MODEL_LOADING.md`: guide to static 3D model loading in the engine —
  `ModelInstance` (preserved node hierarchy, per-part materials, triplanar
  fallback) versus `MeshAsset` (flattened single mesh, dominant material),
  asset mounts and `v12://` resolution, material and texture import rules,
  embedded texture extraction, UV-channel selection, import conventions, the
  static/skeletal split, WorldML usage, lifecycle and troubleshooting.
- Renderer-agnostic UI boundary cleanup (Phase 5). The Paper implementation
  (`ProwlPaperRenderer`, `PaperCanvasRenderer`, `PaperWorldCanvasSystem`,
  `PaperSurfaceInput`, `OrigamiDockHost`) moved from `V12-Engine` into
  `V12.Paper`; namespaces are unchanged so existing backend code stays
  source-compatible. `PaperMesh` is now toolkit-free (`System.Numerics` colors
  plus a neutral `UiBrush`), and the engine gained the `IUiSource` contract.
  `RenderFrameProducer` accepts an `IUiSource` (constructor parameter) and no
  longer creates Paper objects; `V12.Paper.PaperUiSource` implements world
  layout, stepping, pointer feeding and key/text routing. NovaV2 wires a
  `PaperUiSource`; MonoGame/Pulsar, Rockstar and Nova v1 reference `V12.Paper`;
  `GameRoot` no longer auto-registers a Paper `IUIRenderer`. `UiBoundaryTests`
  enforce that the engine assembly contains no Paper implementation and that
  the UI contracts contain no toolkit types. Follow-up (5b): the Origami
  code-editor contract (`ICodeEditor`, `CodeLanguages`) still references Prowl,
  so `V12-Engine` keeps its Prowl package reference until that contract moves.

### Removed

- The legacy `V12.Core.Interfaces.IRenderer` and everything the engine loop did
  with it: `GameRoot.renderer`/`uiRenderer`, the `"IRenderer"`/`"IUIRenderer"`
  registry resolution in `Initialize`, and the packet/UI build and `step()`
  calls in `V12Tick`. `V12.Host` no longer registers a renderer under the old
  key (it would have cast a `V12.Rendering.IRenderer` to the deleted interface)
  and `IsHeadless` reports whether a pipeline is attached. NovaV2's runtime is
  the reference `IRenderFramePipeline`; TwoDog-style snapshot hosts can assign
  their own. MonoGame and Rockstar keep their existing renderer classes and now
  call `BuildRenderPacket()` from their host loop. Docs updated in
  `Docs/RendererContract.md`, `Docs/BUILDING_A_RENDERER.md`,
  `Docs/RENDERER_CHECKLIST.md`, `Docs/ARCHITECTURE.md` and `NovaV2/README.md`.

- The dead client-grab path: `PhysicsBodyComponent.ClientHeld`, `HeldPosition`,
  `HeldRotation`, `LastGrabMoveMs`, its `[Remote] Grab/GrabMove/Release` methods,
  and the `ClientHeld` branches in `PhysicsLocomotionSystem`. Session links never
  dispatched those RPCs, and grabbing now goes through `RequestSimulatingUser`.

- `TransformComponent` from the engine and V12.Basic. Elements own their pose
  through `IWorldElement.LocalTransform`.
- TransformComponent mirroring from `Element.LocalTransform`, renderer
  placement, SVG, lights, and physics locomotion.
- Implicit `ViewportComponent.RenderWorld` world claiming, the first-match
  viewport scan, and `FrameSnapshot.ActiveViewportIds`. Views are explicit
  `RenderViewComponent` entries now.

### Fixed

- XR tracked heads and hands no longer render through fixed-step
  interpolation. `Element.InterpolateRenderPose` (also on `IWorldElement`) lets
  the host mark a pose it writes every rendered frame; a direct element uses its
  exact local pose and composes against the exact parent world. NovaV2XRService
  marks the head and both hands direct while XR is active and restores them when
  it stops. Before this, the hands were blended from the two fixed-step snapshots
  taken around the last tick, so on a 72/90/120 Hz headset or panel (Quest,
  Android, Steam Frame) they visibly trailed the headset by a frame or two and
  jittered whenever the render and simulation rates did not line up.
- NovaV2 now re-publishes XR controller buttons and axes after every fixed step,
  not only once per rendered frame. `InputActionMap` drops host-published name
  axes at the end of each fixed step, so a frame that ran two steps read a
  released trigger and a centred stick on the second one. That is what made XR
  movement stutter and input feel a frame late on high-refresh devices, and it
  made a trigger-only grab (a runtime that does not publish `<side>_trigger_click`)
  grab and release itself on the next step, which read as the hovered box
  flashing and never staying in hand. `GrabberComponent.ReleaseGraceTime`
  (default 0.05 s) is the belt to that braces: a held body is not dropped until
  the trigger has read released for the whole window, so one zeroed step cannot
  bounce a grab.
- `GrabberComponent` latches the grab press instead of reading only the held
  state. A click or trigger tap that goes down and back up between two fixed
  steps now still grabs (the next step drops it, as a tap should), so desktop
  mouse picks and quick XR trigger taps no longer fall through on a slow or
  uneven frame. XR aim is also resolved while the trigger is up, so the shared
  laser, the HUD prompt and the sample highlight show what is under the hand
  before the player commits.
- `GrabberComponent.AimGraceTime` (default 0.08 s) keeps the last aim through a
  single missed raycast. Pointing at a crate no longer blinks its highlight when
  one cast in a run misses; a real look-away still clears inside the window.
- The patched-conic gravity field now carries a source's `FrameAcceleration`.
  A planet on a scripted track is kinematic, so the physics backend never
  accelerates it; the ship inside its SOI was left with a world-space tangent
  velocity and drifted outward instead of staying with the planet. The
  SpaceFlight scene publishes each `PlanetOrbitComponent`'s centripetal
  acceleration into its gravity source, and the patched frame applies the local
  body's pull plus that frame acceleration. Ancestor tidal gradients are no
  longer added: the projected conic, reset speed and telemetry all use the local
  `mu`, so the field and the predicted path now agree. Fields that leave
  `FrameAcceleration` at zero get the local two-body pull without a frame term.
- SpaceFlight now clears the backend's default world-down gravity as soon as
  `BasicRegistry` registers the physics service, instead of relying on the
  scene build finding a non-null backend later. The live orbit path is back to
  the committed cinematic behavior: the full conic in the orbit camera, hidden
  in the close chase camera, where the camera sits on the ribbon's tangent. The
  float bubble threshold is 100,000 units, so sharing Earth's heliocentric
  speed no longer rebases the origin several times a second.
- Spawning an element with a position-only transform no longer produces a zero
  rotation and zero scale. The introspection `Spawn` op fills identity rotation
  and unit scale when the deserialized `TRS` still has its zero defaults, writes
  the normalized pose back to the command for the journal, and `spawn_element`
  now sends a complete position/rotation/scale transform.
- V12 MCP failures now carry the probe's reason instead of a generic invocation
  error. Read-only 403s, missing receipt ids, refused writes
  (`accepted: false`) and transport/TLS failures return an `isError` tool result
  naming the op, request id and cause; the probe also answers unhandled route
  exceptions with a JSON `error` instead of closing the connection.
- NovaV2's Android host now defaults to sensor landscape
  (`display/window/handheld/orientation=4`), so a phone held in either
  landscape direction, including a clamp-style USB controller, stays upright.
  The previous fixed landscape orientation was upside down in one of the two
  landscape positions.
- `DesktopInputSource` now accepts gamepad input alongside the keyboard:
  left stick moves, right stick looks, A jumps, the left shoulder sprints, X
  grabs and Y interacts. Movement and look sticks have a configurable deadzone,
  and the right trigger is a second grab input with a trigger deadzone. The host
  also refreshes raw pad axes before each fixed step, so a 120 Hz simulation
  does not read zero movement on the second step of a rendered frame.
- `GrabberComponent` no longer requires mouse capture for a gamepad grab. The
  mouse source stays separate, so clicking to focus the window still does not
  pick up a prop, while a controller can grab on a phone or in a controller-only
  session. The right trigger, X and the right stick click grab.
- Emission without an emission map now binds a 1x1 white texture. Some mobile
  drivers (the PowerVR on the Pixel 10) sampled an unbound emission sampler and
  produced a rainbow face whenever the aim highlight enabled emission.
- Clamp controllers that do not report their face buttons in the current HID
  mode still have playable jump/grab: the left and right stick clicks jump, the
  left trigger is an analog jump edge, and the right stick click grabs.
- Paper ships an embedded Open Sans fallback font. Android has no desktop font
  directories and `EnumerateSystemFonts` returns nothing there, which made
  `ProwlPaperRenderer.step` throw a `NullReferenceException` and left the HUD
  with zero meshes. The embedded font removes that platform dependency.
- NovaV2 lays Paper out at the project's design resolution and stretches the
  presented UI target to the real drawable. A 390px HUD card stays a readable
  fraction of the screen on a 420dpi 2424x1080 phone instead of staying 390
  physical pixels wide, and pointer coordinates are mapped back into the design
  surface for UI clicks.
- NovaV2 now finds an embedded Android pak in `res://gamepaks/`, not only at the
  package root. A pak placed there was exported correctly but never selected, so
  the host fell through to the demo world: the pak's `"Xr": true` was never read,
  XR never started, and OpenXR logged `No viewport was marked with use_xr` while
  the headset stayed black. The embedded descriptor is also checked in
  `res://gamepaks/`, and a relative `pak` name resolves beside it.
- `GodotTextureLoader` loads `res://` textures through `ResourceLoader` before
  falling back to `Image.Load`. An exported build ships the imported `.ctex`, not
  the source PNG/JPG, so the old path logged `Loaded resource as image file, this
  will not work on export` and rendered untextured materials on device.
- The bundled OpenXR action map no longer binds `system/click` on the Quest touch
  controllers. Meta's runtime rejects that io path with
  `XR_ERROR_VALIDATION_FAILURE`, which made `suggestBindings` fail for every Meta
  profile and left controller input dead. The left `menu/click` binding remains.
- Player forward was `+Z` in `WalkMotionMode`, the opposite of the engine's
  element-forward convention, so W and XR stick-up walked backwards. Forward is
  now `(-sin yaw, 0, -cos yaw)` and strafe is derived from it, with yaw seeding
  matching.
- Desktop look used `BindAxis` for `mouse_dx`/`mouse_dy`, which clamps to `[-1,1]`
  and made mouse look effectively dead. Both are delta axes now, and
  `PlayerIntent.LookDelta` receives the real pixel travel.
- Platform carry compounded: the walk mode shaped the body's absolute velocity
  while the rig added the carrier again, so standing still on the mover ramped the
  player up until it was launched. The carrier is now `PlayerBody.CarrierVelocity`,
  subtracted before input/friction and added back once.
- Mouse capture took several clicks. Right-click toggled capture, so every second
  click released the pointer again, and a click that only focused the window
  looked like it did nothing. `PlayerViewRigComponent` now captures on press and
  never toggles; the host releases on Escape and on window focus loss, and
  `GodotMouseCapture` focuses the window before applying the mode. The desktop
  `GrabberComponent` also ignores grabs while the pointer is free, so clicking to
  lock the mouse no longer picks up a prop.
- `InputActionMap` lost mouse travel: a delta axis kept only the newest event per
  update, so several motion events from a faster host frame collapsed into one.
  Delta-bound names now accumulate until the next update; stick axes still take
  the latest value.
- XR movement used the rig yaw instead of the head. `PlayerBody.MovementYaw` /
  `HasMovementYaw` and `PlayerRigComponent.SetMovementYaw` let the view rig pass
  the tracked head yaw, so a stick push follows where the player looks while the
  rig yaw still turns the hands. Desktop leaves it unset.
- XR hands trailed the body. The view rig wrote the floor origin from the rig's
  pre-physics read; it now re-follows from `GameRoot.OnFixedUpdate`, after the
  physics step and element sync, so the origin and hands use the simulated pose.
- XR jump was bound to the left primary only (X on Quest). It now accepts either
  primary, with the right one first as the old motor had it, and the dynamic step
  keeps a 0.12s coyote window so a one-frame ground-probe flicker cannot drop a
  jump.
- A screen-space `CanvasComponent` is interactive by default, so a HUD with no
  controls still consumed pointer events over its rect. In fullscreen a stale UI
  viewport made that rect shorter than the window, leaving a bottom strip where
  clicks reached the game: capture (right click) only worked there, and clicks
  over the HUD did nothing. `PhysicsPlayground` marks its HUD canvas
  `Interactive="false"` (the VoxelPlanet crosshair already did), and `NovaV2Runtime`
  re-reads the drawable size every tick and frame instead of trusting a resize
  event, so a fullscreen toggle cannot leave the screen UI short of the bottom
  edge.
- XR could start with the view at floor level when the runtime hands out a
  head-local reference space (no floor). `NovaV2XRService` detects it once from the
  first valid head pose and lifts the render origin, logging which space it found;
  a proper floor/stage space is left unchanged.

- Screen-space canvas input no longer leaks to whole-viewport overlays.
  `CanvasComponent.Interactive` is captured on `UINode`, and Paper marks a
  non-interactive canvas box `IsNotInteractable`, so a decorative crosshair or
  HUD overlay does not report `WantsCapturePointer` and swallow gameplay
  clicks. The VoxelPlanet crosshair opts out with `Interactive="false"`.
- `V12-Samples/VoxelPlanet` now pins `V12.Voxel` in a static constructor.
  A pak loader parses its worlds before `IV12Gamepack.Initialize` runs, so the
  previous load in `Initialize` was one step too late: `WorldMLParser` reported
  `Unknown component type 'VoxelPlanetComponent'` and skipped the planet even
  though `V12.Voxel.dll` was present and loaded moments later.
- `NovaV2.Shared` still requested `Godot.NET.Sdk/4.7.0` while the host and
  `project.godot` target 4.8. MSBuild ignored the older SDK (`MSB4240`) and
  resolved the shared project against the host's SDK; it now declares
  `4.8.0-beta.3` directly, so a standalone build of the shared project matches
  the host instead of silently targeting 4.7.
- Restoring `Finite.V12.Pak` failed with `NU1101: Unable to find package
  V12.Bindings`. The Pak nuspec declares `V12.Bindings` (it uses the bindings
  runtime to load Contract component assemblies), but `vcsdk sync` never packed
  it because it lives below the root-level discovery scan. Both pack paths now
  include it, and the package resolves from the same feed version as the rest of
  the engine.
- `tools/check-v12-deps.ps1 -IncludePackages` required a `V12.All.dll` that does
  not exist. Dependency-only metapackages (no `lib/` assembly) are now skipped
  when building the required-assembly set.
- `tools/pack-purr.ps1` omitted Physics, Gravity and Skeletal even though
  `Finite.V12.Basic` and the Voxel/Skeletal modules depend on them, so a feed
  produced by that script alone could not restore those packages. The list now
  matches the modules `vcsdk sync` packs.

- World teardown leaked components. `WorldManager.Close` (and the direct
  `GameRoot.Worlds` removal path) dropped the world tree without calling
  `OnDetach`/`OnDestroy`, so event subscriptions, script runtimes and backend
  resources outlived the world. There is now one teardown,
  `World.DetachAll()`, which walks the tree and detaches + destroys every
  component; `WorldManager` calls it on close and on direct removal, and
  `WorldContentSwap` (hot reload) reuses it instead of its own copy.
  `Element.RemoveComponent` now also calls `OnDestroy` after `OnDetach`.
  `PhysicsBodyComponent.OnDetach` destroys its backend body, which is the
  reported symptom: a closed world used to leave Bepu bodies alive in
  `PhysicsService` and still colliding. `PhysicsService.BodyCount` /
  `StaticBodyCount` expose the maps for diagnostics.
  `World.RemoveElement` deliberately still does not detach: removing an element
  is also how a reparent works, so detaching there would break moving a live
  subtree between worlds.
  Teardown also releases the component's process-wide `SyncValue` registry
  entries. `SyncRegistry.Unregister(ISyncValue)` removes by instance and refuses
  to delete a replacement that took the same key; `SyncValueScanner` is the one
  enumeration used by both the session channel and teardown, so registration and
  cleanup cannot drift apart.
  Tests: `V12.Architecture.Tests/WorldTeardownTests` checks recursive detach,
  close, direct removal, the physics body count, contract pinning, and that detach
  and `RemoveComponent` unregister values.

- Contract components now release their VM object. `ContractComponentRegistry`
  pins the handle (`ContractRuntime.PinHandle`) before the constructor runs and
  `ContractComponent.OnDetach` unpins it, so a closed world's script instances
  become collectable instead of staying rooted for the life of the session. This
  needed a VM change: the ObjektRT collector only rooted statics and interpreter
  stacks, so a handle held by CLR host code had no root at all and could be swept
  while the component was still calling into it. `Runtime.PinObject` /
  `UnpinObject` / `PinnedObjectCount` / `IsObjectAlive` are the host root API.
  Tests: the ObjektRT runtime suite pins/collects/unpins/collects, and
  `WorldTeardownTests.ContractComponent_DetachReleasesTheVmHandle` compiles a
  `.ct` component, checks it is pinned after allocation, and checks the pin is
  gone after `RemoveComponent`.

- `SyncValue<T>` no-write-wins: two peers writing the same value both advanced to
  the same counter, so `TryApplyRemote` rejected `version <= local` on both sides
  and every remote update was dropped for as long as both kept writing. The
  packed `(clock, writer)` stamp makes the winner total and deterministic, and
  `TryApplyRemote` now compares against the last accepted stamp rather than a
  recomputed one (which let a duplicate from a higher writer id re-apply).
  `V12.Architecture.Tests/ValueSyncMultiWriterTests` covers tie-break, stale
  rejection, clock adoption, and a real three-root loopback relay.
- Element tree consistency. `World.AddElement`/`RemoveElement` and
  `Element.AddChild`/`RemoveChild` now index and unindex whole subtrees, so
  `FindElementById` no longer misses live descendants or returns detached ones.
  `AddChild` detaches from the old parent before attaching (a reparent no longer
  leaves the element in two children lists), refuses cross-world moves, and
  refuses cycles. `AddComponent`/`RemoveComponent` lock the element's own world
  instead of the focused world. `Element.Active` and `ComponentBase.Active` are
  dirty-tracked, so toggling visibility re-captures the frame.
- `vcsdk pack`: every dependency DLL from the publish output is staged, not
  just those whose names avoid the `System.`/`Microsoft.` prefixes. The pack is
  `--no-self-contained`, so the output never contains the shared framework and
  the old name filter only dropped real NuGet dependencies
  (`Microsoft.Extensions.*`, `Microsoft.Data.Sqlite`, `System.Text.Json`, ...).
  A pak that referenced one of those loaded with the assembly missing even
  though the game shipped it. `bin/` now mirrors the publish output and only
  `V12*.dll` stays out, so the renderer's engine copy remains authoritative.
- `V12.Physics`: capsule colliders now use the requested total height.
  Bepu's `Capsule.length` is the length of the internal segment, so the old code
  built a capsule `2 * radius` taller than its visual mesh and its
  `ColliderComponent.Height`. Capsule characters floated above the floor and the
  ground probe stopped short of the surface. `BepuShapeFactory` and `BepuInertia`
  now share one capsule-dimension helper, and `CharacterCapsule_RestsAtItsRequestedTotalHeight`
  covers the regression.
- `V12.Physics`: `DestroyBody` disposes the body's shape with
  `Shapes.RemoveAndDispose` instead of leaking it until the simulation is
  disposed. The gravity snapshot is refreshed before every substep, so a body
  that sleeps mid-step cannot make later substeps use another body's gravity
  scale. Rotation locks and damping now apply before integration, not after.
- `V12.Physics` helpers: `BepuBodyExtensions.SetMass` honors its mass argument,
  and `BepuInertia.WithMass` rescales the inverse inertia tensor as well as the
  inverse mass. A custom `IGravityField` that reports a mismatched source count
  can no longer make the integrator read past its snapshot.
- `V12.Gravity`: `OrbitalMechanics` rejects non-finite Stumpff/Newton
  intermediate values instead of returning a NaN state.
- `V12.Basic`: `PhysicsLocomotionSystem` passes `ColliderComponent.IsTrigger`
  through to the backend and honors the legacy `RigidBodyComponent.IsKinematic`
  flag when `PhysicsBodyComponent.BodyType` is still at its default.
- SpaceFlight: prograde and retrograde burns use velocity relative to the
  dominant body, not the ship's world velocity. The predicted-orbit tube now
  builds local geometry and follows the body with the element transform, so
  planetary motion no longer rebuilds the whole mesh every refresh. The scene is
  idempotent on C# hot reload, the time-warp levels match the 8x fixed-step
  budget, planets are lit while the Sun stays unlit, and navball marker dots
  face the camera instead of turning edge-on.
- SpaceFlight: removed the stale `SpaceFlightScene.cs.orig` and
  `spaceflight-scale.patch` artifacts.
- SpaceFlight: the ship no longer pole-vaults off a planet on touchdown. The
  visible 28 x 26 x 42 hull now uses a 28-unit sphere contact proxy. A box
  collider caught a leading corner on the curved surface and converted forward
  speed into a 74-85 m/s outward hop (about 450-500 units up, repeating as
  skips), which read as an elastic bounce. The planet is kinematic and the ship
  is 12.2 t, so mass cancels out of the response; the contact shape was the
  cause. Telemetry also reports planet-relative speed while the contact used to
  see world speed, so the same fix makes the reported speed match the physics.
- A model's own material flags now survive import. `GameRoot.ApplyModelMaterial`
  rebuilt the ambient-blocking fallback from albedo, metallic, roughness and the
  texture paths only, so `DoubleSided`, `Unlit`, emissive colour and emission
  strength were dropped: a two-sided shell (a GLB skybox sphere) was drawn
  back-face culled from inside and emissive-only materials came out as lit white
  surfaces. `IModelMaterialSource` carries those flags now (defaulted, so an
  existing source still compiles) and `MeshAsset` reports them from the model's
  dominant material.
- UI clicks now repaint. NovaV2 renders on demand, and a click that changed a
  tab, toggle, checkbox, slider or named action only marked network-dirty, so the
  screen kept showing the old state until some other input forced a frame. The UI
  setters and `UiActions` now call `GameRoot.MarkRenderDirty`. Covered by
  `ScreenUiTabsTests`, which drives real Paper pointer events.
- Toggle and checkbox clicks now write their state back to the component.
  `CaptureUI` used to hand the renderer only the component's delegate, so the
  node flipped its own copy, the next capture re-read `IsOn`/`Checked`, and the
  widget snapped back. `SetToggled`/`SetChecked` keep the component authoritative.
- Sliders are click-to-set across `Min`..`Max` and show their current value in
  NovaV2 instead of behaving like a toggle chip. Drag is not wired yet, and the
  value is quantised by `Step` when one is authored.
- NovaV2 Paper UI no longer throws `Texture #N is stale or unknown` after a
  frame with no UI output (a world swap, for example). `PaperUiDrawBuilder`
  cached the 1x1 white fallback texture across frames, but the resource cache
  retires textures that go a frame unused, so the cached handle reached
  `CreateMaterial` after its texture was destroyed. The handle is now requested
  from the cache every frame. Covered by `PaperUiDrawTests`.
- World-space canvases are no longer also drawn into the screen-space overlay on
  NovaV2. `ProwlPaperRenderer` only skipped them when it owned the world-canvas
  system; with `PaperUiSource` owning them it drew a second copy.
  `WorldCanvasesExternal` marks that case.
- `RectComponent.Width`/`Height` are honoured by the Paper renderer, and an
  unsized rect hugs its content. Previously the size was ignored and the box
  stretched over its parent, which made a card behind a layout impossible.
- WorldML parse errors report the original `XmlException` message. The fragment
  retry used to wrap the document and report a misleading "XML declaration must
  be the first node" instead of the real problem. The retry is also skipped for
  documents that already carry a declaration.
- The live C# compiler references package assemblies shipped beside the host,
  not just `V12*` and Serilog. Scripts that call APIs whose signatures use
  package types (`PaperPalette.FromHex` returning `Prowl.Vector.Color`, for
  example) failed with `CS0012` under `--hot-reload`.
- WorldML warns once when a short component type name is ambiguous and reports
  which type won. `ButtonComponent` and `ProgressBarComponent` exist in both
  `V12.Components` and `V12.Components.UI`, so the UI widget silently lost to
  the legacy component.
- Bepu dynamic bodies now get a real inertia tensor from their shape and mass.
  Previously `BodyInertia { InverseMass = 1/m }` left the tensor at zero, so
  torque, tipping and tumbling were no-ops. Runtime mass changes recompute it.
- The Bepu backend now honors `PhysicsBodyDesc.GravityScale` and `CanSleep`;
  both were carried by the description but never applied. `GravityScale = 0`
  is weightless, and `CanSleep = false` keeps a body awake.
- Ground probes follow the local gravity direction instead of always casting
  world `-Y`, so character bodies can ground on a spherical planet.
- Sphere and capsule meshes now use outward-facing triangle winding. The old
  order rendered inside-out on back-face culled backends (NovaV2/Godot), which
  showed the far shell as a crescent on planet-sized spheres.
- `GamepackLoader.LoadFromDirectory` resolves each DLL to an absolute path
  before handing it to `AssemblyLoadContext.LoadFromAssemblyPath`. Relative
  paths from `Directory.EnumerateFiles` made every directory gamepak fail to
  load in NovaV2.
- Gamepak dependency resolution now probes the host's assembly directory, the
  host base directory, the gamepaks root and the requesting assembly's
  directory, instead of only searching already-loaded assemblies. This fixes
  `FileNotFoundException` for `V12.Gravity`/`V12.Physics` when a gamepak's
  `OnStart` is the first code to touch a lazily-loaded transitive dependency.
  NovaV2.Host also touches both assemblies at startup so WorldML can resolve
  gravity components deterministically.
- Renderer deployment skips `*.tmp` files. A Godot export can leave a
  full-size `NovaV2.tmp` beside the host when a run is interrupted; it was
  being copied into the game output as a 98 MB duplicate.
- `InputService.SendEvent` now broadcasts raw keyboard edges to every handler
  even when a UI handler sets `Handled`. Paper/World-UI handlers register before
  game action maps, and a focused element was swallowing every key event, so
  game keybinds stopped working after UI focus. Pointer, wheel and text events
  still stop at the first consumer; games can check
  `InputService.UiCapturesKeyboard` if they want to suppress keybinds while
  typing. Covered by `InputServiceTests`.
- NovaV2 pulls its window to the foreground and grabs focus on launch when not
  running as an editor hint. Launches from a terminal or IDE otherwise left
  keyboard focus on the console, which made every keybind look dead.
- Physics no longer advances from wall-clock time, which fixes time scale,
  pause-adjacent catch-up behavior, and nondeterministic stepping.
- Name-based input axes now keep their sign. `InputActionMap` previously folded
  per-frame name axes through `Math.Max`, so every negative direction (stick
  left/back, motion axes) was clamped to zero and XR sticks could only move one
  way. Each frame now takes the latest signed value.
- `NovaV2XRService` resolves the local `Player` through the focused world and
  every hydrated session, not just `ActiveWorlds`. A client world is
  `WorldAuthority.Remote`, so the old lookup returned null after the cache
  refresh and stopped writing poses and following the rig, even though the
  headset camera kept tracking.
- The multiplayer demo maps XR stick-up to forward (the stick reports +Y when
  pushed forward) and moves relative to the headset yaw.
- Multiplayer avatars in XR now use a body pose captured from the tracked rig:
  the body root sits on the floor under the headset, with head and hands stored
  relative to that body. Host-driven and client-driven VR therefore show the
  same body position, yaw, and tracked parts instead of leaving the body at its
  spawn point.
- An XR peer adopts its host-assigned avatar spawn position once, so two peers
  that loaded the same world file no longer start with their bodies inside each
  other before either one moves.
- XR right-stick turning: the rig rotates smoothly around the headset, and
  movement stays relative to the resulting facing direction.
- The demo controller re-reads the authored `Player` transform on its first
  tick. Components attach before the world parser finishes writing transforms,
  so solo/desktop play previously started at the world origin and overwrote the
  authored spawn position.
- Input button edges now latch across fixed steps. A quick right-click, Escape
  tap, pad tap, or headset button press that goes down and up between two
  `InputActionMap.Update` calls still produces both a pressed and released
  edge, so pointer capture no longer silently misses fast clicks.
- `NovaV2InputHandler.ToInputKey` falls back to the logical keycode when the
  physical keycode is `None` or the generic `Pause` value. Remote desktop and
  synthetic input paths report the real key in `Keycode`, so WASD and capture
  keys were previously dropped on those setups.
- Desktop gamepad movement: the left stick drives the same movement axes as
  WASD, and the demo binds Escape as a pointer-capture fallback.
- `V12_MP_DEBUG=1` adds one-second input diagnostics to the demo and raw
  left-stick logging to the XR service.
- The multiplayer host hides its local XR hand meshes while its own avatar is
  visible, so a second pair of hands no longer renders over the replicated ones.
- The V12 BSON transient-member convention now applies to every `IComponent`,
  not only types in the `V12` namespace. Game components in other namespaces
  no longer serialize `SyncValue` or delegate members by accident.
- WorldML Euler extraction now round-trips combined pitch, yaw, and roll
  without drifting.
- WorldML serializer no longer synthesizes TransformComponent.
- Pak template tests now search recursively for expanded template children.
- Linux audio silence. OwnAudioSharp's ALSA enumeration includes the `null` PCM
  ("Discard all samples (playback) or generate zero samples (capture)"), and the
  own-audio backend took the first device when ALSA had no default, so a machine
  whose real sink could not open ran with a fully initialised, completely silent
  engine. Device selection now skips null/dummy devices while real hardware is
  available, tries every remaining device before failing startup, and reports the
  enumerated list when none opens. `AudioDeviceInfo.IsSilent` exposes the check,
  `AudioSystem` logs a warning when only a silent sink exists, and NovaV2 accepts
  `--audio-device <name>` to choose the output device explicitly.

## Migration notes

### Transforms

Replace:

```csharp
element.AddComponent(new TransformComponent(4f, 0.5f, 0f));
```

with:

```csharp
element.SetPosition(4f, 0.5f, 0f);
```

or set `element.LocalTransform` directly. `GetOrAddTransform()` now returns a
`TransformHandle` view and does not attach a component.

### WorldML

Replace:

```xml
<Component type="TransformComponent" x="4" y="0.5" z="0" rotationY="45" />
```

with:

```xml
<LocalTransform>
  <Position>4,0.5,0</Position>
  <Rotation>0,45,0</Rotation>
</LocalTransform>
```

Old TransformComponent nodes are still read as pose data. They are not attached
as components.

### SyncValue

Remove `[BsonIgnore]` from `SyncValue<T>` properties. The BSON convention and
WorldML serializer skip them by type.

### Wire compression

Payloads of 512 B or more are Brotli-compressed behind a `V12C` header. A build
from before this change cannot read them: update both peers together. Small
payloads (including normal value batches) are unchanged and still raw BSON.
Tune with `AncientCompressor.MinBytesToCompress` / `BrotliQuality` /
`BrotliWindow` if the fixed step shows compression cost.

Version stamps are now `(clock << 16) | writerId` rather than a bare counter. The
payload is still one `uint64`, so nothing changes on disk, but a build from
before this change and one after it must not be mixed in one session: each side
would read the other's stamps as a different ordering. Update both peers.

Code that treated `SyncValue<T>.Version` as "number of writes" should use
`SyncValue<T>.ClockOf` / `WriterOf`, or keep its own counter. Do not assume
`Version` starts at 1 or increments by exactly one: the clock is UTC
milliseconds.

### Fixed step

Code that assumed one `GameRoot.Update(dt)` call equals one simulation tick must
be adjusted. Use `SimulationTick`, `SimulationTime`, or `FixedUpdate` / `StepOnce`
when exact tick control is required.

### Camera

Update fully qualified references:

```csharp
V12.Basic.Components.CameraComponent // old
V12.Components.CameraComponent        // new
```

## Related documents

- [`BUILDING_GAMES.md`](BUILDING_GAMES.md)
- [`RENDERER_AGNOSTIC_UI.md`](RENDERER_AGNOSTIC_UI.md)
- [`../V12-Engine/Docs/SIMULATION_TIMING.md`](../V12-Engine/Docs/SIMULATION_TIMING.md)
- [`../V12-Engine/Docs/SYNC_VALUE_GUIDE.md`](../V12-Engine/Docs/SYNC_VALUE_GUIDE.md)
- [`../V12-Engine/Docs/WORLDML_BINDINGS.md`](../V12-Engine/Docs/WORLDML_BINDINGS.md)

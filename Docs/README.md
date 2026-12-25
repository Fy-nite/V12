# V12 Docs

Cross-repo documentation for the V12 engine, its optional packages, renderers,
and authoring tools.

| Document | Purpose |
|---|---|
| `ARCHITECTURE.md` | Repo map, ownership rules, renderer and UI boundaries, data flow |
| `BOUNDARY_REFACTOR_PLAN.md` | Staged plan for the V12.Paper / V12.Editor split and cleanup |
| `WORKING_ON_V12.md` | Checkout, build, test, and contribution workflow |
| `GAMEPAK_PROJECTS.md` | .NET game paks: component discovery, MSBuild reference keys, pak layout and manifest keys |
| `BUILDING_FOR_ANDROID.md` | Android APK/AAB export: SDK/JDK setup, embedding the pak in `res://`, signing, Quest XR, troubleshooting |
| `MODULES.md` | Module system and mod paks: loadable code, `module.json`, dependencies, diagnostics, host integration |
| `HOT_RELOAD_NOVAV2.md` | NovaV2 `--game --hot-reload`: live C# compile, world swaps, limits |
| `MCP.md` | V12 MCP: live scene read/write, the loadable probe, inspector API (screenshots, picking, watches, performance, timeline, diff, wait/step, bug bundles), tools, security |
| `INPUT_SYSTEM.md` | Input events, `InputActionMap`, key bindings, and rebinding |
| `BUILDING_A_RENDERER.md` | Implementing a backend renderer against V12 packets |
| `RENDERER_CHECKLIST.md` | Acceptance checklist for a custom renderer: requirements, tiers, wiring and tests |
| `RendererContract.md` | Normative contract between the engine and a renderer |
| `RENDER_TEXTURES.md` | User-owned render textures: CPU-writable pixel arrays, dirty-region uploads, camera targets, material sampling |
| `SHADERS.md` | Custom shaders: the `shader://` asset, Godot's three doors, and the phase plan |
| `MODEL_LOADING.md` | Model import: static and skinned trees, `StaticMesh` + renderer, mounts, materials, textures, and import conventions |
| `FEDERATED_INSTANCES.md` | VNode/V12 split, world regions, host leases and handoff, workers, identity, and optional federation |
| `PEER_HOSTING_AND_AUTHORITY.md` | Implementation plan for peer-hosted regions, per-entity authority and epochs, gateway-first clients, and freeze/snapshot/resume host handoff |
| `SIMULATING_USER.md` | Who simulates an element, the welcome/`AssignSimulatingUser` call sequence, physics ownership, and current gaps |
| `RENDERER_AGNOSTIC_UI.md` | Plan for screen-space and world-space UI as engine-owned meshes, with engine picking and headless simulation |
| `WORLD_SESSIONS_AND_PERMISSIONS.md` | Multi-world sessions, focus and hidden worlds, per-world connections, fine-grained permissions, temporary worlds and orbs |
| `BUILDING_GAMES.md` | Gameplay cheatsheet: fixed-step rules, transforms, WorldML, SyncValue, and common recipes |
| `WORLDML.md` | WorldML reference: document shape, element/component dialects, values, lists, references, templates, saving rules, hot reload |
| `WORLD_SAVE_AND_SNAPSHOTS.md` | Runtime world saves (`.v12save`), UID identity, compressed BSON, restore rules and in-memory snapshots |
| `worldml.xsd` | XSD 1.1 schema for WorldML, generated from every `ComponentBase` type: attribute validation and editor completion |
| `COMPONENT_REFERENCE.md` | Component catalogue for WorldML: type names, properties, defaults, units, and copy-paste recipes for scenes authored without a GUI editor |
| `CONTRACT_TIME_AND_CALENDARS.md` | Simulated clock vs wall clock for scripts, and how to build a deterministic in-universe Gregorian date-time |
| `CONTRACT_BINDINGS_PACKAGE.md` | Building, installing and verifying the V12 Contract bindings package (`.coi`), plus the facade gap |
| `PLAYER_RIG.md` | Shared local player: one intent pipeline, exclusive input source and motion mode, remote/null sources |
| `VEHICLE.md` | `V12.Vehicle`: raycast suspension, tires and surface grip, drivetrains, wheel presets, driver seats and the demo |
| `RAIL.md` | `V12.Vehicle.Rail`: generic guided-vehicle layer: Bezier/straight rails with generated editable mesh, dynamic carriers that derail, couplings, drivable motors and cab telemetry |
| `LOD_FOCUS_ANCHORS.md` | Terrain detail around vehicles and other moving points: the `ILodFocusAnchor` contract, `VoxelFocusAnchorComponent`, collision, tuning, multiplayer |
| `Audio.md` | `V12.Audio` contract, the OwnAudioSharp backend, buses, effects and the game adapter |
| `MANAGED_AUDIO.md` | Managed C# DSP: procedural sources, reusable effect chains, bus chains, the mixer surface and writing effects |
| `VOICE.md` | Networked voice chat: listener/speaker/microphone model, Opus pipeline, host relay, threads and limits |
| `PLAYER_PHYSICS_AND_PREDICTION.md` | Player command and body-step split, physics character controller, prediction overlay, Boneworks-style constraints |
| `TOOLS.md` | Equipped tools: `ITool`, `ToolComponent`, toolbelt, laser/hit sharing, the factory, the world editor commands/modes, grab sphere, snap surfaces and writable dynamic variables |
| `INTERACTION_AND_LAUNCHER.md` | Launcher and editor status: writable dynamic variables, media, sockets, computer, terminal, save state (JSON), media catalog/codex, launcher room scene, undo, world editor with authority and command networking, gizmo, grab sphere, snap surfaces |
| `SCENE_SWITCHING.md` | Loading, focusing, hiding and unloading worlds; button-to-loading-to-game flow, player continuity, desktop/XR behaviour, and known gaps |
| `VOXEL.md` | Deformable voxel planets: field, brushes, chunk meshing, performance, limits |
| `AVATAR_PARTS.md` | Building avatar parts in Blender: per-part source contract, add/modify a part step by step, build, verify, troubleshoot |
| `CHANGELOG.md` | Engine change history and migration notes |

Other docs remain close to their code:

- Engine internals: `V12-Engine/Docs/`, including the
  [SyncValue&lt;T&gt; usage guide](../V12-Engine/Docs/SYNC_VALUE_GUIDE.md)
  and the [simulation timing guide](../V12-Engine/Docs/SIMULATION_TIMING.md)
- Godot/Nova: `Nova/Docs/` and `Nova/Nova.Shared/readme.md`
- Studio: `V12Studio/docs/`

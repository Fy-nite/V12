# V12 Architecture

V12 is split into a small renderer-agnostic engine, optional extension packages, backend renderers, and authoring tools. The split exists so the engine can run with any renderer, with or without the Paper UI stack, and with or without an editor.

## Repo map

| Repo | Assembly / package | Role |
|---|---|---|
| `V12-Engine` | `V12` / `Finite.V12` | World, ECS, components, rendering contracts, UI contracts, WorldML, physics contracts |
| `V12.Physics` | `V12.Physics` / `Finite.V12.Physics` | Bepu 2 backend, shape/inertia/impulse extensions, fixed-step physics service |
| `V12.Gravity` | `V12.Gravity` / `Finite.V12.Gravity` | Point-gravity fields, gravity source components, double-precision orbital mechanics |
| `V12.Atmosphere` | `V12.Atmosphere` / `Finite.V12.Atmosphere` | One environment query: pressure, oxygen, temperature, fluid, density and wind from altitude, volumes and sealed compartments |
| `V12.Voxel` | `V12.Voxel` / `Finite.V12.Voxel` | Deformable voxel terrain: SDF base, chunked surface-nets meshing, distance LOD, streaming, brushes |
| `V12.Voxel.Physics` | `V12.Voxel.Physics` / `Finite.V12.Voxel.Physics` | Optional static chunk colliders for `V12.Voxel` through the engine physics contract |
| `V12.Basic` | `V12.Basic` / `Finite.V12.Basic` | Gameplay components, systems, building helpers, player seats |
| `V12.Vehicle` | `V12.Vehicle` / `Finite.V12.Vehicle` | Raycast-suspension vehicles: wheels, tire/surface presets, drivetrains, seats and builders |
| `V12.Voice` | `V12.Voice` / `Finite.V12.Voice` | Voice pipeline: Opus framing, jitter buffer, packet-loss concealment, gate. No networking, no engine |
| `V12.Bindings` | `Finite.V12.Bindings` | Contract script bindings for .NET components and hosts (Roslyn-based). Assembly and namespace stay `V12.Bindings`; also referenced by `Finite.V12.All` |
| `V12.Paper` | `V12.Paper` / `Finite.V12.Paper` | Prowl Paper, Origami and Quill UI implementation (optional) |
| `V12.Runtime` | `V12.Runtime` / `Finite.V12.Runtime` | Renderer-agnostic runtime: simulation tick, input, audio, Paper UI layout and UI/frame capture |
| `V12.Editor` | `V12.Editor` / `Finite.V12.Editor` | Editor interaction: viewport service, gizmo, inspector (optional) |
| `V12.Pak` | `V12.Pak` / `Finite.V12.Pak` | `.v12pak` archive loading and packing |
| `V12.Host` | `V12.Host` / `Finite.V12.Host` | Pak selection, `GameRoot` lifecycle, renderer-agnostic host |
| `V12.Headless` | `V12.Headless` | Windowless host: `V12.Host` plus `V12.Runtime` with no render pipeline, for dedicated servers and CI |
| `Nova` | `Nova.Shared` | Godot 4 renderer and frontend |
| `V12.Monogame` | `V12.Monogame` | MonoGame/Pulsar renderer |
| `V12Studio` | `Studio.Core`, `Studio.Editor` | Authoring tool and Godot editor host |

`V12.Editor` is a separate assembly and repo. The engine and renderers do not reference it; only the Studio host and the editor session do.

## Ownership rules

| Layer | May know about | Must not know about |
|---|---|---|
| `V12-Engine` | `System.*`, `Contract.Runtime`, its own contracts | Godot, MonoGame, Nova, Prowl, V12Studio, BepuPhysics, `V12.Physics`, `V12.Gravity` |
| `V12.Physics` | `V12-Engine`, BepuPhysics | Godot, MonoGame, Nova, Prowl, V12Studio, `V12.Basic` |
| `V12.Gravity` | `V12-Engine` | BepuPhysics, `V12.Physics`, Godot, MonoGame, Nova, Prowl, V12Studio, `V12.Basic` |
| `V12.Atmosphere` | `V12-Engine` | Godot, MonoGame, Nova, Prowl, V12Studio, `V12.Basic` |
| `V12.Voxel` | `V12-Engine` | BepuPhysics, `V12.Physics`, `V12.Gravity`, Godot, MonoGame, Nova, Prowl, V12Studio, `V12.Basic` |
| `V12.Voxel.Physics` | `V12-Engine`, `V12.Voxel` | BepuPhysics, `V12.Physics`, `V12.Gravity`, `V12.Basic`, Godot, MonoGame, Nova, Prowl, V12Studio |
| `V12.Basic` | `V12-Engine`, `V12.Physics`, `V12.Gravity` | Godot, MonoGame, Nova, V12Studio |
| `V12.Vehicle` | `V12-Engine`, `V12.Physics`, `V12.Basic` | `V12.Gravity`, BepuPhysics types, Godot, MonoGame, Nova, Prowl, V12Studio |
| `V12.Voice` | `System.*`, Concentus | `V12-Engine`, `V12.Audio`, networking, Godot, MonoGame, Nova, Prowl, V12Studio |
| `Finite.V12.Bindings` (`V12.Bindings` assembly) | `V12-Engine`, `V12.Basic`, Roslyn | Godot, MonoGame, Nova, Prowl, V12Studio |
| `V12.Paper` | `V12-Engine`, Prowl | Godot, MonoGame, Nova, V12Studio |
| `V12.Runtime` | `V12-Engine`, `V12.Rendering`, `V12.Audio`, `V12.Paper` | Godot, MonoGame, Nova, backend-specific window/presentation code |
| `V12.Editor` | `V12-Engine` | Godot, MonoGame, Nova (backend specifics) |
| `V12.Host` | `V12-Engine`, `V12.Rendering`, `V12.Pak` | Godot, MonoGame, Nova, Prowl, backend implementation details |
| `V12.Headless` | `V12-Engine`, `V12.Host`, `V12.Runtime` | Godot, MonoGame, Nova, Prowl, any platform window or renderer |
| `Nova` / `V12.Monogame` | `V12-Engine` packet contracts, backend SDK | Editor internals, `V12.Paper` internals, pak selection |
| `V12Studio` | `V12-Engine`, `V12.Basic`, `V12.Paper`, `V12.Editor`| `Nova` , Backend implementation details |

These rules are enforced by `V12.Architecture.Tests` and the project reference graph.

## Host boundary

The host decides what game runs. A renderer backend decides how pixels happen.
They are separate things even when one executable contains both.

`V12.Host` owns pak selection (`V12PakResolver`), pak loading, gamepak
initialize/start, world selection and the `GameRoot` lifecycle. A shell owns the
process, the platform surface, the frame pump and presentation; it assigns an
`IRenderFramePipeline` to the root. With no pipeline the root simulates without
drawing, so a game can start with no backend at all. `V12.Headless` is that
shell: it loads through `V12.Host`, owns no window and installs no pipeline.

A renderer must not resolve or load paks, read `game.json`, pick a world, or
assemble gameplay services. If a backend needs to know which game is loaded, the
wrong layer is doing the work. `NovaV2Runtime` supplies the Godot renderer,
presentation, input and XR session, then hands pak selection, loading, shader
registration and the pak cache to `V12.Host`.

`NovaV2` is split along the same line. `NovaV2.Shared` is the renderer and
presentation host (`NovaV2Renderer`, `GodotPresentationHost`, texture loading)
and references only `V12-Engine` and `V12-Rendering`. `NovaV2.Host` is the app
shell and owns input, audio, Paper UI, XR, hot reload and the runtime loop.

```text
shell (Godot app / MonoGame app / libgodot embedder / console)
  -> V12.Host   pak, root, services, lifecycle
     -> IRenderer          frames and GPU resources
     -> IPresentationHost  surfaces and window events
```

## Renderer boundary

The engine decides placement. Renderers mirror the tree and draw it.

A renderer may consume only these contracts:

- `RenderPacket` (`Core/Interfaces/Renderer/RenderPackets.cs`)
- `FrameSnapshot` (`Core/Rendering/FrameSnapshot.cs`)
- `UIFrame` (`Core/Rendering/UIFrame.cs`)
- `ViewportInfo` (`Core/Rendering/IViewportRegistry.cs`)
- `IRenderTarget` and its opaque `object NativeHandle`
- The interfaces `IRenderFrameSource` (engine-side host capture), `IRendererStatus`, `IViewportRegistry`, `IDirectTransformProvider`

Ids are the only identity a renderer should pass around: `long ElementId`, `long ViewportId`.

The engine does not resolve a renderer. `GameRoot.V12Tick` advances the
simulation, then calls the host-assigned `IRenderFramePipeline.Render(deltaTime)`
without handing it a `GameRoot`. The host's `FrameHost` reads only an
`IRenderFrameSource` for capture. A pipeline
is free to be the new push path (NovaV2: `CaptureFrame` -> `RenderFrameProducer`
-> `V12.Rendering.IRenderer.Submit`) or a snapshot/packet path (a backend that
applies the capture to its own scene mirror). `IRendererStatus` is the optional
probe surface (`GetFPS`, `GetAllInfo`, screen size, mouse lock); it is never
used to draw.

A renderer must not:

- Walk `IWorldElement`, `World`, `GameRoot`, or `V12.Components.*`.
- Call `GetComponent<T>()` on live engine objects.
- Hold live component references in packet DTOs.
- Mutate live component state. Use `IDirectTransformProvider`, fired callbacks, or the command/queue path instead.

See `RendererContract.md` for the full contract and `BUILDING_A_RENDERER.md` for a walkthrough.

## Viewports

A viewport is a camera rendering into a texture. The renderer owns that:

- create a render target for each viewport element id
- draw scene renderables into it (`RenderableSnapshot.ViewportId`)
- publish `ViewportInfo` (rect plus camera matrices) through `IViewportRegistry`

The renderer does not pick, orbit, or draw gizmos. `V12.Editor` builds a ray from
the published camera, calls `SceneQuery`, and turns the hit into selection or a
gizmo drag. Hotkeys come from the input/action system, not the renderer. The
gizmo tree is stamped with the scene view's id (`RenderFilterComponent.ViewId`)
and sized from the editor camera, so editors with side-by-side scene/game views
draw it only in the scene view; the game view stays gizmo-free.

## UI boundary

The engine owns the UI model and capture:

- UI components (`Core/Components/UI/*`)
- `GameRoot` capture into `UIFrame`
- `IUIRenderer` and `IUIProvider` contracts

`V12.Paper` owns the Prowl implementation:

- `ProwlPaperRenderer`, `PaperCanvasRenderer`
- `PaperUIProvider`, `ProwlUIProvider`
- Origami components (`CodeEditor`, `DockSpace`, `DockPanel`)
- Paper palette, mesh and inspector helpers

A host that wants Paper calls `V12.Paper.PaperRegistration.Register(root)` before the runtime starts. A host that wants a different UI implements `IUIRenderer` and does not reference `V12.Paper`.

## Data flow

```
Game thread (fixed clock)
  GameRoot.V12Tick
    -> GameRoot.Update (0..N fixed steps)
    -> IRenderFramePipeline.Render(dt) (host-supplied FrameHost)
         -> CaptureFrame     -> FrameSnapshot
         -> CaptureUI        -> UIFrame (host lays it out)
         -> producer.TryBuild -> RenderFrameLease
         -> IRenderer.Submit
    -> FrameMark

Host presentation
  IPresentationHost surfaces; the host presents RenderFrame.PresentTarget
```

The render thread never reads the world tree. Snapshot and packet synthesis is the engine's job; frame construction and submission belong to the host's pipeline.

## Where to add code

| Change | Location |
|---|---|
| A new engine component | `V12-Engine/Components`, with `[ComponentEntry]` and `BuildInspector` if it should appear in editors |
| A physics backend, shape, inertia or body extension | `V12.Physics` |
| A vehicle wheel, tire/surface preset, drivetrain or vehicle builder | `V12.Vehicle` |
| A seat, carrier anchor or other player attachment | `V12.Basic/Player` |
| A gravity field, gravity source or orbital mechanic | `V12.Gravity` |
| A voxel field, terrain brush or chunk mesher | `V12.Voxel` |
| A physics collider for voxel terrain | `V12.Voxel.Physics` (backend contract only, no Bepu reference) |
| A new gameplay system | `V12.Basic/Systems` or game code |
| A new UI widget model | `V12-Engine/Components/UI` plus a `UIFrame` mapping |
| A new Paper widget | `V12.Paper` |
| A new editor tool | `V12.Editor` |
| Audio/Paper composition for a host | `V12.Runtime`, never a renderer |
| A new renderer | Its own repo, referencing `V12-Engine` and `V12.Rendering` only |

## Related docs

- `BOUNDARY_REFACTOR_PLAN.md` - the staged split plan
- `RendererContract.md` - normative renderer contract
- `WORKING_ON_V12.md` - contribution and build guide
- `BUILDING_A_RENDERER.md` - renderer implementation walkthrough

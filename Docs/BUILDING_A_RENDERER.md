# Building a Renderer

> **Current contract:** new renderers target `V12.Rendering.IRenderer`
> (`Submit(RenderFrameLease)`, resource handles, `IRendererLifecycle`). The
> engine loop is host-fed: `GameRoot.V12Tick` advances the simulation and calls
> the `V12.Core.Rendering.IRenderFramePipeline` the host assigned. NovaV2 is the
> reference pipeline and `vcsdk new renderer` scaffolds the contract.
>
> This guide describes the older **packet path** that MonoGame and Rockstar
> still drive from their own host loop via `GameRoot.BuildRenderPacket()`. It is
> kept for those backends; do not start new work here.

A V12 renderer turns engine packets into backend objects. It does not own the world, does not decide placement, and does not read components from the render thread.

This guide uses the Godot/Nova backend as the reference, but the same shape applies to MonoGame, OpenTK, a headless recorder, or a test renderer.

## The rule

V12 decides placement. The renderer mirrors the tree and draws it.

Allowed inputs:

- `RenderPacket` (`Meshes`, `Nodes`, `Sprites`, `Texts`, `Lights`, `Cameras`, `Environment`)
- `FrameSnapshot` (`RenderableSnapshot`, `AudioSourceSnapshot`)
- `UIFrame` (`UINode` tree)
- `ViewportInfo` (`IViewportRegistry`)
- `IRenderTarget` and its opaque `NativeHandle`

Forbidden:

- `IWorldElement`, `World`, `GameRoot`, `ComponentBase`, `V12.Components.*`
- `GetComponent<T>()` on a live element
- Reading or writing element `LocalTransform`, `MaterialComponent`, `ToggleComponent`, and friends
- Holding live components in renderer state or packet DTOs

Use `long` ids. `ElementId` and `ViewportId` are the only identity a renderer needs.

## Registration

The engine no longer resolves a renderer. A host creates the engine, builds a
frame pipeline around its renderer, and assigns it:

```csharp
var root = new GameRoot();
var renderer = new MyRenderer();
var producer = new RenderFrameProducer(renderer, width, height);

root.RenderPipeline = new MyHostPipeline(producer, renderer); // called by V12Tick
root.Registry.Register("IViewportRegistry", renderer);        // required for tools
```

There is no `"IRenderer"` registry key. A backend that can answer probe questions
(`GetFPS`, `GetAllInfo`, screen size, mouse lock) may also implement
`IRendererStatus` and be registered under `"IRendererStatus"` for inspectors.

A packet-based host keeps its own loop and asks for a packet explicitly:

```csharp
root.V12Tick(deltaTime);
if (root.ConsumeRenderDirty())
{
    renderer.QueueItems(root.BuildRenderPacket());
    renderer.step();
}
```

If the host also draws UI, capture it and hand it to its UI backend:

```csharp
renderer.ApplyUI(root.CaptureUI());
```


## What to implement (legacy packet backend)

```csharp
public sealed class MyRenderer : IRendererStatus, IViewportRegistry
{
    public int GetFPS() => 60;

    public RendererInfo GetAllInfo() => new();

    public void QueueItems(RenderPacket packet)
    {
        // Keep the latest packet, or merge it. Do not walk the world.
        _pendingPacket = packet;
    }

    public void RemoveItems(RenderPacket packet) { }

    public int GetScreenWidth() => _width;
    public int GetScreenHeight() => _height;

    public bool LockMouse { get; set; }

    public void step()
    {
        // Called by the host frame loop. Apply pending work on the render thread.
        ApplyPendingPacket();
    }

    public void ApplySnapshot(FrameSnapshot snapshot)
    {
        // Optional alternative to QueueItems. Entries are keyed by ElementId.
        ApplySnapshotEntries(snapshot);
    }

    public void ApplyUI(UIFrame frame)
    {
        // Reconcile controls by UINode.Id. Never read V12 components here.
        ApplyUiNodes(frame);
    }

    public IReadOnlyList<ViewportInfo> Viewports => _viewports;
}
```

Keep `step()` cheap. Do the work on the render thread, not inside `QueueItems` if the queue is filled from a worker thread.

## Packet fields

`RenderPacket.Nodes` mirrors the hierarchy:

- `ElementId`
- `ParentId`
- `Local` (element-local matrix)
- `World` (precomposed, when `HasWorld` is true)

`RenderPacket.Meshes` carries:

- `ElementId`, `ViewportId`, `Active`, `World`
- material fields (`Albedo`, `Metallic`, `Roughness`, `BlendMode`, `Unlit`, `NoDepthTest`, texture paths)
- `Mesh` (`IMeshRenderable`)

`MeshDraw.Mesh` is still a live interface in the current engine. Treat it as geometry only: read `MeshPoints`, `Indices`, and `Material`. Do not cast it to a component type, do not read an owner, and do not mutate it. The target is to replace it with raw arrays in the packet.

`RenderPacket.Lights`, `Cameras`, and `Environment` are already in the packet. Do not call `FindElementsWithComponent<...>` in the renderer.

## Placement

- Mirror the tree from `Nodes` (`ElementId` + `ParentId`).
- Apply `Local` to the backend node, or `World` if `HasWorld` and your backend needs absolute transforms.
- Meshes carry no transforms. A mesh's world is its element's world.
- Missing parent: fall back to identity, never crash.

## Materials

Use the material fields on `MeshDraw`. Do not read `MaterialComponent` from the world.

A backend that needs a native material builds it from the packet fields and caches it. Texture paths are in the packet.

## UI

A renderer that targets `V12.Rendering.IRenderer` has nothing UI-specific to
implement. UI arrives as ordinary draw items:

- the engine declares an orthographic UI view (`RenderViewIds.ScreenUi`) and
  `PaperUiDrawBuilder` emits its meshes into it;
- `RenderFrame.PresentTarget` names the surface to present; `null` means the
  host's presentation surface;
- `RenderFrameProducer.ScreenUiTargetPolicy` lets a host ask for the UI in an
  engine-owned target instead (`UiTargetPolicy.OwnTarget`);
- pointer, wheel, key and text input arrive through `InputService` like any
  other input; layout, hit-testing and focus stay in the engine;
- `RenderTargetDesc.UpdatePolicy` defaults to `OnSubmit`: render the target
  when the host submits a frame, not on every engine tick. `Continuous` is the
  opt-out for targets that must update independently.

World-space UI is even simpler: it arrives as ordinary scene meshes
(`ViewId = 0`, the canvas's world id, scene layer, placed by `DrawItem.World`).
There is no canvas texture, canvas view or UI quad to implement. Picking and
focus are engine-side too: forward pointer/keys into `InputService` and the
engine raycasts canvases, maps pixels and routes keys.

The host opts into a UI implementation by giving the frame producer an
`IUiSource` (`V12.Paper.PaperUiSource` when using Paper). The renderer never
sees that object: it only receives the resulting draw items.

Draw the view, draw the meshes, present the named surface, and stop there. Do
not special-case fonts, rounded corners, clipping, canvas placement or widget
state.

The older packet path still exists for hosts that want it: `IUIRenderer.ApplyUI`
plus a backend-specific `PaperFrame` renderer (`MonogamePaperUIRenderer`,
`RaylibUIRenderer`). The engine no longer drives it; the host calls
`GameRoot.CaptureUI()` and hands the frame over itself. New backends consume UI
as draw items through the producer instead.

## Editor interaction

Editor interaction is not renderer code. A renderer may implement the seams:

- `IViewportRegistry` - viewport rects and camera matrices
- `IInputSource` - per-frame input snapshot
- `IDirectTransformProvider` - latency-free transform writes by element id

The viewport service and gizmo belong in `V12.Editor`. A game renderer should not implement editor orbit, picking, or gizmo logic.

## Picking

Use the engine's `SceneQuery` on the game side. Do not read back meshes or RIDs from the renderer.

The renderer exposes viewport and camera data through `IViewportRegistry`; the engine casts the ray against its own geometry.

## Threading

A typical host has two threads:

- Worker thread: `GameRoot.Update`, packet/snapshot capture.
- Render thread: `ApplySnapshot`, `QueueItems` drain, `ApplyUI`, backend uploads.

Treat packets and snapshots as immutable after capture. Do not touch backend objects from the worker thread.

## Checklist

- [ ] The host assigns an `IRenderFramePipeline`; the renderer is never
      registered under a registry key.
- [ ] `ApplySnapshot` / `QueueItems` never walk the world tree.
- [ ] No `V12.Components.*` import in the renderer project.
- [ ] No `GetComponent<T>()` or `WorldTransform` reads.
- [ ] Ids are the only cross-thread identity.
- [ ] `ApplyUI` reconciles by `UINode.Id`.
- [ ] Editor behavior is not implemented in the renderer.
- [ ] `dotnet test V12.Architecture.Tests` passes.

For the full acceptance list against the current `V12.Rendering.IRenderer`
contract, including frame ownership, handles, device epochs and resource
dependencies, see `RENDERER_CHECKLIST.md`.

# Interaction, tools and the launcher

> Status: the tool core, undo/selection foundation, `WorldEditorTool` and its
> command modes, the gizmo, the launcher media/socket/computer/terminal core and
> save state, the media catalog/codex, the launcher room scene, the grab sphere
> and snap surfaces are implemented. The engine-side interaction/tools/launcher
> stack is complete; authored game content and separate subsystems are out of
> scope for this document. The tool contract itself is in
> [`TOOLS.md`](TOOLS.md).

## Status

| Area | State |
|---|---|
| `ITool`, `ToolContext`, `ToolHit` | Implemented |
| `ToolComponent`, `LaserComponent` | Implemented |
| `ToolbeltComponent`, `ToolFactory` | Implemented |
| `ToolDefinitionComponent`, `EquippableComponent` | Implemented |
| `GrabberComponent` ray grab | Implemented (pre-existing) |
| `GrabberComponent` shared laser hit | Implemented |
| `IWorldCommand`, `CommandHistory`, `SelectionService` | Implemented |
| `WorldEditorTool` (Select/Move/Rotate/Scale/Spawn/Inspect/Delete/Paint) | Implemented |
| `WorldEditorTool` authority gate | Implemented |
| `EditorCommandNetwork` (transform/spawn/delete/reparent/property/material/socket/duplicate/paint/undo/redo) | Implemented |
| `DynamicVariableSpaceComponent` / `DynamicVariableComponent` | Implemented |
| Dynamic variable `TrySet` / write authority | Implemented |
| `MediaItemComponent`, `SocketComponent`, `SocketableComponent`, `ComputerComponent` | Implemented |
| `TerminalComponent`, `LauncherStateComponent` | Implemented |
| `LauncherStateComponent` JSON file persistence | Implemented |
| Launcher room scene (`V12-Samples/Launcher/Scenes/Launcher.worldml`) | Implemented |
| `MediaCatalog` / `MediaEntry` / `CodexComponent` | Implemented |
| `GrabSphereComponent` | Implemented |
| `SnapSurfaceComponent` / `SnapPointComponent` / `SnapService` | Implemented |
| `GizmoComponent` | Implemented |
| `MediaReaderComponent` | Not needed; replaced by scoped dynamic variables |
| Launcher tool | Not needed; interaction + sockets + terminal UI |

## Principles

1. **One active tool per hand.** `ToolComponent` owns one `ITool`, exactly like
   `PlayerRigComponent` owns one `IPlayerMotionMode`. The belt is an ordered
   list, not a second active writer.
2. **One ray.** `LaserComponent` owns the ray, the hit and the beam. Tools and
   grabbers read `Laser.Hit` when a matching laser is present; snap surfaces use
   their own surface math.
3. **Data components plus systems.** Triggers, sockets, snap surfaces and
   dynamic variables are data; a system reads them. Avoid per-object `Update`
   logic where a shared system is possible.
4. **Scoped dynamic variables.** A space is a scope, not a global dictionary.
   Lookups are child-scoped, no world-wide fallback.
5. **Authority-aware edits.** Every edit command checks
   `SimulationAuthority.NeedsClaim`/`WorldSession.IsSimulatedLocally` before
   applying. Remote-owned elements are rejected and the gizmo hides for them.
6. **Engine names stay generic.** The lore names live in Scramble/EcoVR content,
   not in V12 contracts.

## Implemented tool core

See [`TOOLS.md`](TOOLS.md) for the full contract and example. The short version:

```text
ToolComponent -> ITool -> LaserComponent.Hit -> ToolHit
ToolbeltComponent -> ordered tools -> ToolComponent.SetTool
```

- `ITool` has `Enter`, `Tick`, `Exit`, `Primary`, `Secondary`, `Use`.
- `ToolComponent` owns one tool, binds the actions and resolves the laser.
- `LaserComponent` handles desktop camera / XR hand origin, the player-body
  skip, the hit, and a transient beam.
- `ToolbeltComponent` equips from code or from an item with
  `EquippableComponent` + `ToolDefinitionComponent`.
- `ToolFactory` is a construction service, not a runtime mode registry.

Input conflict: `ToolComponent` and `GrabberComponent` both bind left mouse and
the XR trigger today. The grabber already reads `LaserComponent.Hit`, but the
buttons are shared. A scene should disable one of them; this is a scene setup
choice, not missing stack work.

## Grab sphere

Implemented as `GrabSphereComponent` in `V12.Basic/Grabbing`. It creates a
`GrabSlot` child and holds every eligible item inside the radius under that one
slot.

```csharp
public enum GrabMode { Auto, Parent, Spring }

[ComponentEntry("GAMEPLAY", "Grab Sphere")]
public sealed class GrabSphereComponent : ComponentBase
{
    public float Radius { get; set; } = 0.5f;
    public int MaxTargets { get; set; }
    public bool RequireGrabbable { get; set; } = true;
    public GrabMode Mode { get; set; } = GrabMode.Auto;
    public float FollowSharpness { get; set; } = 18f;
    public float MaxFollowSpeed { get; set; } = 12f;
    public float BreakDistance { get; set; } = 1.5f;
    public float ThrowMultiplier { get; set; } = 1f;
    public float MaxThrowSpeed { get; set; } = 12f;
    public Vector3 HoldOffset { get; set; }
}
```

- The sphere scans for `GrabbableComponent` items within `Radius`, up to
  `MaxTargets`. The current scan is a radius query; a sphere trigger collider
  can replace it later.
- `Parent` items go under the `GrabSlot` child and follow its transform.
- `Spring` items stay at the world root; the body is driven toward the slot by
  a capped velocity, with gravity disabled while held.
- `Auto` chooses `Parent` for no body and `Spring` for a dynamic body. A dynamic
  body is never parented.
- `GrabbableComponent.IsHeld` is set while held, so sockets and other systems
  do not steal the item.
- `TryGrab(element)` and `ReleaseAll()` are public; `Grabbed`/`Released` events
  fire for both paths.
- The ray grabber reads `LaserComponent.Hit` when a matching laser is present;
  it falls back to its own cast only when no laser applies.

## Snap surfaces

Implemented as `SnapSurfaceComponent`, optional `SnapPointComponent`, and
`SnapService` in `V12.Basic/Snapping`. This is for prints, shelves and desks:
the object finds the surface, not the other way round.

**Implemented components**

```csharp
[ComponentEntry("GAMEPLAY", "Snap Surface")]
public sealed class SnapSurfaceComponent : ComponentBase
{
    public string SurfaceMeshName { get; set; } = "Mesh";
    public Vector3 FaceNormal { get; set; } = Vector3.UnitY;
    public float GridX { get; set; } = 0.25f;
    public float GridY { get; set; } = 0.25f;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public bool PreferLargestFace { get; set; } = true;
    public bool SnapRotation { get; set; }
    public float RotationStep { get; set; } = 45f;
    public float MaxDistance { get; set; } = 0.4f;
    public string FilterTags { get; set; } = "";
}
```

`SnapPointComponent` on the object can override the automatic face, but it is
optional. The automatic path is preferred for hammers and irregular props.

**Behaviour**

1. `SnapService.TrySnap(element, maxDistance)` is called on release from the
   grabber, sphere or editor. Never every tick.
2. Find the nearest snap surface within `MaxDistance`.
3. Build the surface plane from the surface element's world transform and
   `FaceNormal`.
4. Pick the object's face or support point whose plane is closest to the
   surface. If `PreferLargestFace` is on, bias toward the largest stable face.
5. Project that face onto the surface plane and snap the in-plane coordinates to
   `GridX`/`GridY` plus the offsets.
6. Align the chosen face to the surface. **Do not force an arbitrary yaw**;
   keep the object's current yaw unless `SnapRotation` is explicitly on, then
   round to `RotationStep`.

The hammer behaviour falls out of step 4: if the handle end is closest, it
stands upright; if the head face is closest, it sits upside-down on its head. No
special-case hammer code.

## Undo and the world editor

Undo is the foundation; the editor is built on it.

**Implemented command layer**

```csharp
public interface IWorldCommand
{
    string Description { get; }
    void Apply(World world);
    void Undo(World world);
}
```

`CommandHistory` provides `Execute`, `Undo`, `Redo`, `CanUndo`, `CanRedo` and
`Clear`. A drag snapshots on pointer-down, previews freely, and pushes one
command on pointer-up. `TransformCommand`, `SpawnCommand`, `DeleteCommand`,
`ReparentCommand`, `PropertyCommand`, `MaterialCommand`, `SocketCommand` and
`DuplicateCommand` are implemented.

**Implemented services**

- `SelectionService` — the shared selection across tools and gizmos.
- `CommandHistory` — the local undo/redo stack.

The documented command set and editor modes are complete.

**WorldEditorTool**

One tool with modes, not several tools. The implemented modes are:

`Select`, `Move`, `Rotate`, `Scale`, `Spawn`, `Inspect`, `Delete`, `Paint`.

- `Inspect`, `Spawn` and `Paint` are modes, per the merged-tool decision.
- The launcher gets no tool. The PC is a terminal UI with interaction buttons
  and a socket drive.
- `Duplicate` is an explicit method, not a mode. `Paint` applies the tool's
  paint colour and PBR settings to the hit element's material through a
  `MaterialCommand`.

`ITool` stays the same: `WorldEditorTool` reads `Laser.Hit`,
`SelectionService` and `CommandHistory` from the context/service layer. Move
previews directly and commits one `TransformCommand` on release. When the
session has a `NetworkWorldLink`, the tool attaches an `EditorCommandNetwork`:
rotate, scale, move, spawn, delete, reparent, property, material, socket,
duplicate, paint, undo and redo replicate to the other peers. `Reparent`,
`SetProperty`, `SetMaterial`, `SetSocket` and `Duplicate` are explicit methods,
not modes; reparent preserves the world pose and rejects cycles. `Paint` is a
mode that builds a `MaterialState` from the tool's paint settings and runs a
`MaterialCommand`. A client sends to the host, the host checks the sender
simulates the element, applies the command and forwards it; remote commands
never enter the local undo history. `Use` undoes and `Redo` redoes (bound to R /
gamepad X); the command returned by `CommandHistory.TryUndo`/`TryRedo` is
published as its resulting transform, spawn, delete, reparent, property,
material, socket or duplicate state.
A client spawn is sent without adding it locally; the host validates the actor,
assigns or preserves the ids, and broadcasts the authoritative subtree back to
every client, including the author.

## Dynamic variables and media

The goal is to delete `MediaReaderComponent`. A media item exposes data; a
space scopes which values can be read where.

**Implemented contracts**

```csharp
public interface IDynamicVariableProvider
{
    bool TryGetVariable(string name, out DynamicValue value);
    bool TrySetVariable(string name, DynamicValue value) => false;
}

public sealed class DynamicVariableSpaceComponent : ComponentBase
{
    public string SpaceName { get; set; } = "Media";
    public string Namespace { get; set; } = "media";
    public bool SearchChildren { get; set; } = true;
    public bool IncludeSelf { get; set; }
}
```

`DynamicVariableComponent` provides arbitrary named values. `MediaItemComponent`
implements `IDynamicVariableProvider` directly and exposes `label`, `pak`,
`world`, `icon`, `kind`, `writable`, `series`, `order`, and lore text.

**MediaItemComponent**

```csharp
public enum MediaKind { Floppy, Cartridge, Disc, Tape, Holo }

public sealed class MediaItemComponent : ComponentBase, IDynamicVariableProvider
{
    public MediaKind Kind { get; set; } = MediaKind.Floppy;
    public string MediaId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Pak { get; set; } = "";
    public string World { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Series { get; set; } = "";
    public int Order { get; set; }
    public string LoreTitle { get; set; } = "";
    public string LoreBody { get; set; } = "";
    public bool Writable { get; set; }
}
```

**Lookup rules**

- A space only resolves providers under its element subtree (plus itself when
  `IncludeSelf` is on). No global fallback.
- The fully qualified key is `Namespace/Name`, for example `media/pak`.
- Duplicate keys under one space: first match wins; keep keys unique per space.
- `TryGet` is a live child-scoped search today. `Refresh` raises `Changed` for
  UI listeners; caching the provider index is a performance optimization, not
  pending stack work.
- `TrySet` resolves the same first matching provider as a read and writes a
  typed value into it. The provider's owner element must be simulated locally;
  a remote-owned element rejects the write. Read-only providers, such as a media
  item with `Writable=false`, keep the default `TrySetVariable => false`;
  writable media accepts metadata writes.
- `DynamicVariableComponent` writes its declared type (string, float, int, bool
  or vector) and raises the space's `Changed` event on success. `TrySetString`,
  `TrySetFloat`, `TrySetInt`, `TrySetBool` and `TrySetVector` are convenience
  wrappers.
- `[Sync]`/`SyncValue` carries the provider values; the space is a query.

**Sockets and the PC**

```xml
<Element name="FloppyDrive">
  <Component type="DynamicVariableSpaceComponent" SpaceName="Media" Namespace="media" />
  <Component type="SocketComponent" SocketType="Floppy" Snap="True" />
</Element>

<Element name="Computer">
  <Component type="ComputerComponent" Power="True" AutoBoot="True" />
  <Component type="TerminalComponent" Title="Scramble" />
</Element>
```

- `SocketComponent` accepts a `SocketType`, holds an occupant, and raises
  insert/remove. `SocketableComponent` on the floppy says it can be inserted.
  With `AutoInsert` on, the socket distance-scans matching `SocketableComponent`
  elements every 0.1s (no trigger volume) and queues the insert until after the
  world read lock is released, because reparenting needs the write lock.
- A socketed item keeps its `PhysicsBodyComponent` so it stays collidable and
  grabbable. `PhysicsBodyComponent` implements `ISocketPhysics`: on insert it
  switches the live body to kinematic, clears velocity and gravity, and the
  physics system skips its simulation while the socket owns the pose. On eject
  the authored body settings are restored untouched, so saving a world with a
  cartridge in a socket does not bake the suspended state into the save.
- `ISocketPhysics` (`OnSocketInserted`/`OnSocketEjected`) is the extension
  point: a custom physics component implements it and sockets suspend/resume it
  without knowing the concrete type. `PhysicsBodyComponent` is the built-in
  implementation.
- Grabbing a socketed item ejects it first (`TryEject(restoreTransform: false)`)
  so it does not teleport back to its pre-insert pose, then the grabber takes
  over the restored dynamic body from where it sits.
- `MediaReaderComponent` is not needed. `ComputerComponent` reads
  `media/pak` and `media/world` from the space when the socket changes.
- `TerminalComponent` is the screen-side binding: `State`, `Pak`, `World`,
  `MediaLabel`, `StatusText`, `Lines`, `ActionLabel`, and `Boot()`/`Eject()`.
  It finds a `ComputerComponent` on the same element, a child, or an ancestor.
  A Paper UI binds to its properties and `Changed` event.
- `LauncherStateComponent` captures and restores socket occupants, inserted
  media, the equipped tool and the current world. `SaveToFile`/`LoadFromFile`
  round-trip those six fields through indented JSON with an atomic replace;
  `SavePath` drives the inspector buttons. A missing or malformed file leaves
  the live component untouched. Capture and restore are scoped to the
  component's owning world, so another focused world cannot overwrite the
  launcher save.
- A shelf is a `SocketComponent` container with the same space; the room save
  uses `LauncherStateComponent.Capture`/`Restore` plus the JSON file.
- `MediaCatalog` is the shared library. Each `MediaItemComponent` publishes a
  `MediaEntry` on attach unless `RegisterInCatalog` is off. Entries sort by
  series, then order, then name.
- `CodexComponent` binds that catalog, tracks `Unlocked` ids and the selected
  entry, and exposes `Entries`/`SelectedEntry`/`Changed` for a Paper UI. The
  launcher save carries the unlock list through `UnlockedMedia`.

**Custom physics components**

There are three levels, and the first two are already supported without engine
changes:

1. **A modifier component.** Add a normal component that finds the sibling
   `PhysicsBodyComponent` and pushes forces, impulses or velocities each tick:
   buoyancy, magnetism, wind, hover. Keep one `PhysicsBodyComponent` per
   element as the single source of truth for the backend body; do not add a
   second body.
2. **A `PhysicsBodyComponent` subclass.** This is the "rigidbody plus extra
   stuff" case. Every physics lookup uses
   `element.GetComponent<PhysicsBodyComponent>()`, which matches subclasses, so
   the locomotion system, grabber, laser, tools, sockets and world sync all
   treat it as the element's body. Add extra serialized settings and override
   `Update`:
   ```csharp
   [ComponentEntry("PHYSICS", "Hover Body", SortOrder = 5, Icon = "wind")]
   public sealed class HoverBodyComponent : PhysicsBodyComponent
   {
       public float HoverHeight { get; set; } = 1.2f;
       public float Lift { get; set; } = 8f;

       public override void Update(float deltaTime)
       {
           // Body is created by PhysicsLocomotionSystem on its first tick.
           // The pass-through methods are null-safe, so an early frame is fine.
           if (Body == null) return;
           float height = Body.Position.Y;
           AddForce(Vector3.UnitY * (HoverHeight - height) * Lift);
       }
   }
   ```
   Public settable properties serialize through WorldML, so the subclass keeps
   its settings in `saves/launcher.worldml`. Keep runtime-only state in private
   fields or get-only properties; the serializer only writes public settable
   properties. `PhysicsLocomotionSystem` still owns body creation, authority
   flips and pose sync; the subclass only adds behavior and parameters.
3. **A different backend.** To replace the simulation itself (a voxel or
   custom solver), implement `IPhysicsBackend` and register it with the host;
   `GameRoot` picks the highest-priority registered backend.

`PhysicsBodyComponent` is intentionally not sealed and its `Update`, `OnAttach`
and `OnDetach` are virtual. Subclass registration is the same as any script
component: stamp `[ComponentEntry]`, give it a public parameterless
constructor, and let `CSharpComponentRegistry` discover it.

**EcoVR milk crate / VFS**

A crate is a `SocketComponent`/`ContainerComponent`; a VFS file is a
`VfsItemComponent` implementing `IDynamicVariableProvider` (`path`, `type`,
`size`, `data`). Keep `VfsItemComponent` in EcoVR. V12 owns the generic space,
socket and container primitives.

## Launcher flow

1. Player grabs a floppy and inserts it into the drive socket.
2. `SocketComponent` raises `OnInsert`.
3. `ComputerComponent` reads `media/pak` and `media/world` from the drive's
   space.
4. `TerminalComponent` shows the title, lore, status and a **Run** action.
5. The game/host handles `BootRequested` and calls the existing world/pak
   switch. Eject returns the media and stops the running world.
6. `LauncherStateComponent.Capture`/`Restore` records shelf slots, inserted
   media, the equipped tool and the current world. `SaveToFile`/`LoadFromFile`
   persist that payload as JSON.

The authored room is
[`V12-Samples/Launcher/Scenes/Launcher.worldml`](../V12-Samples/Launcher/Scenes/Launcher.worldml):
three shelf sockets, the computer with its drive socket and media space, the
terminal screen, the codex and the launcher state. `LauncherWorldTests` loads
that file, lets the room wire itself, captures the state, saves it, ejects the
media and restores the save.

## Lore hooks

Engine names stay generic; the content layer can use the V12/Scramble language:

- Packs are **relics**; Scramble cartridges are the physical media.
- Renderers are **lenses**.
- The laser preview is the **Foreglimpse**; it is only right until someone else
  acts.
- Gizmos are the **Twelve's hands**, or questions the Fabric is still asking.
- A mark on a tool is a hand-print memory of what a maker did.
- The infinite book and the scribing tables are the in-world documentation and
  IDE.

## Build order

1. **Tool core** — done (`ITool`, `ToolComponent`, `LaserComponent`, belt,
   factory, definitions, equippable).
2. **Undo foundation** — done (`IWorldCommand`, `CommandHistory`,
   `SelectionService`, `GizmoComponent`).
3. **`WorldEditorTool`** — done for Select/Move/Rotate/Scale/Spawn/Inspect/
   Delete/Paint, the authority gate and
   transform/spawn/delete/reparent/property/material/socket/duplicate/undo/redo
   command networking.
4. **Dynamic variables** — done (`IDynamicVariableProvider`, component and
   space, `TryGet`/`TrySet` with local-authority writes).
5. **Media and sockets** — done for `MediaItemComponent`, `SocketComponent`,
   `SocketableComponent`, `ComputerComponent`, `TerminalComponent`.
6. **Grab sphere** — done (`GrabSphereComponent`, shared slot, parent/spring
   modes).
7. **Snap surfaces** — done (`SnapSurfaceComponent`, `SnapPointComponent`,
   `SnapService`).
8. **Launcher room** — done: `LauncherStateComponent` + `LauncherPersistence`
   plus the authored room at `V12-Samples/Launcher/Scenes/Launcher.worldml`
   (shelf sockets, computer/terminal, codex, save wiring).
9. **Lore catalog** — engine side done for
   `MediaCatalog`/`MediaEntry`/`CodexComponent` (series/order sorting, unlocks,
   save round-trip). The codex screen and authored catalog entries are game
   content/UI, not pending engine work.

## Scope

This document covers the engine-side interaction, tools and launcher stack. It
is complete. The remaining work called out here is game content or UI authoring
(the codex screen, catalog entries, room dressing) or belongs to separate
subsystems (player prediction, federation, audio backends). The open questions
below are design choices, not pending implementation for this stack.

## Open questions

- `DynamicValue` is a typed struct today. If typed variables become awkward in
  WorldML, revisit a typed component per value.
- Space lookup is intentionally child-only. Parent lookup is a design option,
  not pending stack work.
- Grab sphere default: `Auto` is convenient, but a dynamic prop silently
  becoming a spring might surprise authors.
- Snap face selection: largest face, nearest face, or a weighted mix?
- VFS location: generic `ContainerComponent` in V12, `VfsItemComponent` in
  EcoVR. Do not put EcoVR-specific data into the engine.

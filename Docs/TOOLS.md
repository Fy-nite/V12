# Tools and lasers

> Status: the tool core, the first `WorldEditorTool`, undo/selection, the
> launcher media/socket/computer/terminal core and save state, the launcher room
> scene, the grab sphere and snap surfaces are implemented. The laser is the
> shared aim source. See `INTERACTION_AND_LAUNCHER.md` for the full status.

## The shape

```text
ToolComponent -> ITool -> LaserComponent.Hit -> ToolHit
ToolbeltComponent -> ordered tools -> ToolComponent.SetTool
```

This mirrors the player rig deliberately: one composition root, one active
behaviour, one shared context. The tool is not a component and there is no
global mode registry. A factory only constructs the object; `ToolComponent`
still owns exactly one at a time.

## `ITool`

```csharp
public interface ITool
{
    string Name { get; }

    void Enter(in ToolContext context);
    void Tick(in ToolContext context, float deltaTime);
    void Exit(in ToolContext context);

    void Primary(in ToolContext context);
    void Secondary(in ToolContext context);
    void Use(in ToolContext context);
}
```

`ToolContext` carries the pieces a tool may read:

| Member | Meaning |
|---|---|
| `Root` | The `GameRoot` |
| `Owner` | The element that owns the `ToolComponent` |
| `Tool` | The `ToolComponent` itself |
| `Laser` | The resolved `LaserComponent`, or null |
| `Hit` | The laser's `ToolHit` for this frame |
| `DeltaTime` | Frame delta |
| `PrimaryHeld` / `SecondaryHeld` / `UseHeld` | Held state for drag-style tools; `Primary`/`Secondary`/`Use` are edge-triggered |

`ToolHit` carries `HasHit`, `Element`, `Body`, `Point`, `Normal`, `Distance` and
`Ray`, plus `GetComponent<T>()` for the hit element.

## `ToolComponent`

Attach it to the player or a hand. It owns one `ITool`, binds the actions, and
feeds the tool the laser hit.

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `ToolId` | string | `""` | Factory id used when no tool is assigned in code |
| `Enabled` | bool | `True` | Stop ticking without changing the equipped tool |
| `InputEnabled` | bool | `True` | Let another system own the buttons |

Public API: `SetTool(ITool?)`, `ReloadTool()`, `Tool`, `Laser`, `HasTool`,
`ToolChanged`. `SetTool` calls `Exit` on the old tool before `Enter` on the new
one.

Input bindings:

| Action | Desktop | Gamepad | XR |
|---|---|---|---|
| Primary | Left mouse | Right shoulder | Right trigger click |
| Secondary | Right mouse | Left shoulder | Right grip click |
| Use | `E` | `Y` | Right primary click |

`GrabberComponent` also binds left mouse and the XR trigger. A scene should
disable one of them (`ToolComponent.InputEnabled = false` or
`GrabberComponent.EnableDesktop/EnableXr`) until a tool-aware input router
lands. The grabber already reads `LaserComponent.Hit` when a matching laser is
present; the conflict is only the shared buttons.

## `LaserComponent`

A ray, its hit and a beam visual. Put one on the player or a hand; tools and
grabbers read `Hit` instead of casting their own ray. A matching laser is
authoritative for the grabber; it falls back to its own cast only when no laser
applies.

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `Length` | float | `6` | Ray length, world units |
| `Radius` | float | `0.008` | Beam radius |
| `ColorR`, `ColorG`, `ColorB`, `ColorA` | float | `0.35`, `0.8`, `1`, `0.75` | Beam colour |
| `ShowBeam` | bool | `True` | Draw the beam |
| `Enabled` | bool | `True` | Ray and beam |
| `OriginElementName` | string | `""` | Optional explicit origin element |
| `UseCameraOnDesktop` | bool | `True` | Desktop aims from the camera |
| `UseHandInXr` | bool | `True` | XR aims from the right hand |

Read-only runtime state: `Hit`, `HasHit`, `Origin`, `Direction`, `End`, `Beam`.
Put the laser before the grabber in the component list; the grabber reads the
current hit and does not force a second cast.
The beam is a transient child element with a cylinder mesh, an unlit/emissive
material and a `NonPersistentComponent`, so it never ships in a save.

## `ToolbeltComponent`

An ordered list of tools and the one currently equipped. It resolves the
`ToolComponent` on the same element (or a child named `Tool`).

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| none | | | The list is populated from code or by equipping an item |

Public API: `Add`, `Remove`, `Clear`, `Equip(int)`, `Next`, `Previous`,
`Unequip`, `EquipFrom(IWorldElement)`, `Equipped`, `EquippedIndex`, `Tools`.

`EquipFrom` reads an item's `EquippableComponent` and `ToolDefinitionComponent`,
builds the tool through `ToolFactory`, adds it and equips it.

## `ToolDefinitionComponent` and `EquippableComponent`

`ToolDefinitionComponent` is authoring metadata on a tool item: `ToolId`,
`DisplayName`, `Icon`, `DescriptionText`, `Modes`, `CanEdit`, `CanSpawn`,
`CanInspect`.

`EquippableComponent` marks an item as equipable: `ToolId`, `AttachPoint`,
`TwoHanded`, `CanEquip`. Keep the item's `GrabbableComponent` for the physical
pickup; this is the tool layer on top.

## `ToolFactory`

A small factory service, registered by `BasicRegistry.RegisterAll`. It builds a
tool by id; it does not choose or run one.

```csharp
var factory = GameRoot.Instance!.Registry.Get<ToolFactory>()!;
factory.Register("log", () => new LogTool());
```

`ToolComponent` uses the factory when `ToolId` is set. If the factory is
registered after the component attaches, call `ReloadTool()`.

## A complete example

```csharp
using V12.Basic.Tools;

public sealed class LogTool : ITool
{
    public string Name => "log";

    public void Enter(in ToolContext context)
        => Console.WriteLine($"[LogTool] equipped on {context.Owner.Name}");

    public void Tick(in ToolContext context, float deltaTime) { }

    public void Exit(in ToolContext context) { }

    public void Primary(in ToolContext context)
    {
        if (!context.Hit.HasHit)
            return;

        Console.WriteLine(
            $"[LogTool] hit {context.Hit.Element?.Name ?? "(body)"} " +
            $"at {context.Hit.Point}");
    }

    public void Secondary(in ToolContext context) { }
    public void Use(in ToolContext context) { }
}
```

```csharp
var factory = root.Registry.Get<ToolFactory>();
factory.Register("log", () => new LogTool());
```

```xml
<Element name="Player">
  <LocalTransform>
    <Position>0,0,2</Position>
  </LocalTransform>
  <Component type="LaserComponent" Length="6" />
  <Component type="ToolComponent" ToolId="log" />
  <Component type="ToolbeltComponent" />
  <!-- PlayerViewRigComponent and DesktopCamera as usual -->
</Element>
```

If the factory is not registered before load, open the `ToolComponent` inspector
and press **Reload Tool**.

## Implemented elsewhere

The world editor, undo/selection and the launcher media/socket/computer/terminal
core plus save state are implemented. Their component contracts are in
[`COMPONENT_REFERENCE.md`](COMPONENT_REFERENCE.md#tools) and the full
status/roadmap is in [`INTERACTION_AND_LAUNCHER.md`](INTERACTION_AND_LAUNCHER.md).

- `WorldEditorTool` — Select/Move/Rotate/Scale/Spawn/Inspect/Delete/Paint, plus
  explicit `Reparent`, `SetProperty`, `SetMaterial`, `SetSocket` and `Duplicate`
  methods; `Use` undoes and `Redo` redoes.
- `GizmoComponent` — world-space move/rotate/scale handles, bound to the editor
  mode and selection.
- `IWorldCommand`, `CommandHistory`, `SelectionService` — implemented. The
  editor authority gate rejects remote-owned elements, and
  `EditorCommandNetwork` replicates transform, spawn, delete, reparent, property,
  material, socket, duplicate, paint, undo and redo edits through the session
  link.
- `DynamicVariableSpaceComponent` / `DynamicVariableComponent` — implemented,
  child-scoped `TryGet`/`TrySet`; writes require the provider's owner element to
  be simulated locally. Read-only media items reject writes; `Writable=true`
  media accepts metadata writes.
- `MediaItemComponent`, `SocketComponent`, `SocketableComponent`,
  `ComputerComponent`, `TerminalComponent`, `LauncherStateComponent` —
  implemented. The terminal binds a screen to the computer; the state component
  captures/restores the room and persists it as JSON. `MediaCatalog` holds the
  shared media library and `CodexComponent` tracks unlocks.

Grab sphere, snap surfaces, dynamic variables/media and the first world editor
are implemented; see
[`INTERACTION_AND_LAUNCHER.md`](INTERACTION_AND_LAUNCHER.md).

## In-world framing

For Scramble and V12, the engine names stay generic, but the lore gives them a
face: packs are **relics**, renderers are **lenses**, tool marks are the
Twelve's hands, the laser preview is the **Foreglimpse**, and the editor's
handles are questions the Fabric is still asking. Keep those names in the game
content, not in the engine contracts.

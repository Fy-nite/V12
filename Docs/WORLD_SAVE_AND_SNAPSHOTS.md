# World saves and snapshots

> **Status:** implemented core (`.v12save` v1).
> **Code:** `V12-Engine/Core/Persistence/`, `GameRoot.SaveWorld`/`LoadWorld`.
> **Scope:** one world at a time. Player/game-wide state is a later `GameSave`
> layer.

A `.v12save` is a runtime snapshot of one world. It is not an authoring format:
use WorldML for hand-editable scenes. A save carries every persistent component's
state, the element tree, the world's bubble origin, spawn point and optional
simulation metadata.

## What "identity" means

- **UID is the identity.** Every saved element has a UID. By default saving pins
  a UID onto any element that had none.
- **Numeric element ids are not identity.** On load every element and component
  gets a fresh process id. UIDs survive.
- **Legacy numeric references are a shim.** A few components still store `long`
  element ids (`RenderViewComponent`, `RenderFilterComponent`,
  `ViewportComponent`). They implement `IRemapElementIds`; the loader builds
  `oldId -> newId` from each element's saved `LegacyId`. New references should
  use `ElementRef`/UID selectors.

## Saving

```csharp
var result = root.SaveWorld("saves/room1.v12save", world);
// result.ElementCount, result.ComponentCount, result.Bytes, result.Diagnostics
```

- Skips `NonPersistentComponent` and `LocalOnlyComponent` subtrees.
- Skips `IsPersistent=false` components unless
  `WorldSaveOptions.IncludeRuntimeOnlyComponents` is set.
- `PinUids` defaults to `true`; a save can therefore mark the live world dirty
  while assigning stable UIDs.
- Component serialization is the same BSON path used by the network snapshot
  (`AncientCompressor.CompressComponent`), so lists, dictionaries, references and
  vectors already round-trip.
- `IComponentSaveState` captures state that is `[BsonIgnore]` or otherwise not in
  the component payload. `PhysicsBodyComponent` uses it for linear/angular
  velocity.
- `WorldStateSerializer.Encode` writes `V12S`, a format version, a codec byte and
  Brotli-compressed BSON. If compression does not shrink the payload, the raw
  BSON is written instead. Files are written through a temp file and replaced
  atomically.

## Loading

```csharp
var result = root.LoadWorld("saves/room1.v12save");
// result.World, result.Session, result.ReplacedExisting
```

- If the saved world id is already loaded, that world is replaced in place.
  Local-only root subtrees (the player rig, editor helpers) are preserved by
  default.
- Otherwise a new local world/session is created and optionally focused.
- The whole tree is built before `OnAttach` runs, so `ElementRef`/`ComponentRef`
  selectors resolve.
- Unknown component types and attach failures are diagnostics. Set
  `WorldLoadOptions.Strict` to throw instead.
- Authority, epochs and network ownership are not restored. Loading is a local
  operation; a host that wants peers to receive the new tree must broadcast it
  through `NetworkWorldLink`.

## In-memory snapshots

`CaptureWorldState` returns the same `WorldState` without touching disk:

```csharp
var before = root.CaptureWorldState(world);
// ... gameplay ...
root.RestoreWorldState(before, world);
```

This is the rollback/replay seam. It restores element/component state and world
metadata. Clock/random metadata is captured; pass
`WorldLoadOptions.RestoreSimulationMetadata` and use
`GameRoot.RestoreSimulationState` for an exact replay checkpoint.

## Format safety

- `V12S` magic, `WorldState.CurrentSchemaVersion`, and a codec byte.
- Newer schema versions are rejected; older versions can be migrated.
- Decompression, element-count and depth limits protect against malformed files.
- BSON type names resolve only against assemblies already loaded by the host.
  Load gamepaks/scripts before loading a save that uses their component types.

## What is not saved

- Local-only (`NonPersistentComponent` / `LocalOnlyComponent`) subtrees.
- Runtime-only components unless explicitly included.
- Script VM state: `ScriptComponent` re-runs `on_init`.
- `SyncValue<T>` values unless a component implements `IComponentSaveState`.
- Network authority/session state.

## Related

- [`WORLDML.md`](WORLDML.md) - authoring format, templates, round-trip rules.
- [`SIMULATING_USER.md`](SIMULATING_USER.md) - who owns an element in a session.
- [`PEER_HOSTING_AND_AUTHORITY.md`](PEER_HOSTING_AND_AUTHORITY.md) - host
  handoff, which can use `WorldState` as its snapshot payload.

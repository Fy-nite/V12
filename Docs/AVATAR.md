# Avatars (`V12.Avatar`)

Modular, data-driven avatars: a small definition (slot picks + proportion
sliders + tints) assembled from a shared part library. The definition is what
saves and what replicates — meshes are rebuilt locally, so a custom avatar
costs a few hundred bytes on the wire instead of a model upload.

## Concepts

| Type | Meaning |
|---|---|
| `AvatarDefinition` | What a player picked: library id, base, proportions, one part ref per slot. Serialises to `.v12avatar`. |
| `AvatarLibrary` | A part catalogue: `parts.json` + one GLB per part, with per-part hashes. |
| `AvatarComponent` | Authorable component that builds the visible parts for a definition. |
| `AvatarArmIkComponent` | Reach-limited two-bone arm IK for VR hand tracking. |
| `AvatarPartAttachmentComponent` | Follows a rig bone; implements the fit rules. |
| `AvatarFirstPersonViewComponent` | Hides chosen slots (head family by default) from the local player's first-person views only. |

## Slots

`Body`, `Head`, `Face`, `HandLeft`, `HandRight`, `ShoeLeft`, `ShoeRight`, `Top`,
`Bottom`, `Headwear`, `Optional`.

Default anchor bones: Body/Bottom→`Hips`, Head/Face/Headwear→`Head`,
Hands→`Left/RightHand`, Shoes→`Left/RightFoot`, Top→`Chest`. `Optional` uses the
part's own `anchorBone` (tails, wings, backpacks).

Clothing is layered by slot: `Top` (shirt/jacket), `Bottom` (skirt/trousers) and
`Headwear` (hat/ears/helmet) can all be worn at once, and each is optional — a
definition simply omits the slot. Shoes are per-side because a definition can
hold only one part per slot.

## Rig-less avatars (no armature)

Stylised block parts usually have no skeleton at all. The exporter puts each
part's origin on its joint (neck, wrist, waist, sole), and
`AvatarSlotLayout.For(slot, proportions)` gives the joint position in metres for
a ~1.75 m avatar. `AvatarPartAttachmentComponent.UseStaticPlacement` places the
part there, so an avatar assembles with zero rigging. Arm/leg proportion sliders
still move those joints. As soon as the avatar has a
`SkeletalManagerComponent`, the bone path takes over and the layout is ignored.

## Fit rules (`AvatarFit`)

- **Stretch** — follows the bone and scales with the avatar's proportions.
- **Detached** — anchored at the bone **tip** (first child bone: wrist, ankle),
  keeps its own size. This is what stops hands from stretching when a player
  lengthens their arms. Default for hands and shoes.
- **Rigid** — anchored at the bone origin, never scales.

## Proportions

`AvatarProportions`: `Scale`, `SpineLength`, `ArmLength`, `LegLength`,
`HandScale`, `HeadScale`, all clamped to sane ranges on load. `ArmLength`
drives the VR reach budget: `maxReach = restArmLength × ArmLength`.

## First-person head hiding

`AvatarFirstPersonViewComponent` (attach it next to `AvatarComponent`) keeps the
local player from seeing their own head without taking it away from anyone
else. It writes `RenderFilterComponent.ExcludedViewIds` on the subtrees of the
configured slots instead of deactivating them, so:

- Only the local first-person `RenderViewComponent` views are excluded. A
  mirror, picture-in-picture or another player's screen still draws the head.
- `HiddenSlots` defaults to `Head,Face,Headwear`. Hands, held items and the rest
  of the body are never targeted because they are different slots (and held
  items are not avatar parts at all).
- Views resolve automatically to the active camera simulated by this peer, or
  come from an explicit `ViewIds` list.
- While an XR tracking service is registered it falls back to deactivating the
  slots: the headset camera owns that view, so per-view routing cannot reach it
  (`HideInXr`).

Every peer runs the component, but only the peer simulating the avatar applies
it (`WorldSession.IsSimulatedLocallyInTree`), so you never hide somebody else's
head on their behalf.

## VR arms (reach limit)

`AvatarArmIkComponent` runs as an `Ik` pose stage. Each tracked hand is clamped
into a sphere of radius `maxReach` (2% margin so the elbow never locks); the arm
solves fully extended toward it. `LeftOverreach`/`RightOverreach` report the
shortfall in metres. Clamp-only by default; drawing a detached hand mesh or a
controller prop at the true tracked position is a future per-avatar option.

## Blender export contract (one part per GLB)

`V12.Avatar/Tools/export_parts.py` implements this against a real scene:

```
blender -b "<path-to-avatar.blend>" -P export_parts.py -- "<output-dir>"
```

It exports every part listed in its `PARTS` table, recentres each one on its
joint, scales the whole avatar to metres, prints hashes, and writes a finished
`parts.json` (hashes included) to the output root.

1. One armature, canonical bone names from `parts.json` `bones` (matches
   `SkeletalBoneRole`). Rig-less block parts skip this entirely.
2. +Y up, applied transforms, origin at the part's anchor.
3. One part per file: `parts/<slot>/<id>.glb` (e.g. `parts/hand/hand_block_01.glb`).
4. Skinned parts: armature modifier, same bind pose as the body; declare
   `"attach": "Skinned"`.
5. Rigid parts: no armature needed; declare `"attach": "Bone"` and the anchor
   bone. Hands use `"anchorAtBoneTip": true`.
6. Material slot names: `Skin`, `Cloth`, `Hair`, `Eyes`, `Accessory`.
7. Mirror one hand model for the other side; the exporter emits a second part
   with `rotationZ: 180` (no second file needed).
8. Record each GLB's content hash in `parts.json` (`"hash"`). The library hash
   is sent at join so mismatched clients fall back per slot instead of rendering
   garbage.

Anchors used by the exporter: `bottom_center` (neck, sole, wrist, hem),
`top_center` (waist), `center` (face plate), `min_x`/`max_x` (sideways).

Starter manifest: `Samples/parts.json` (the manifest produced from the real
scene).

## Contributing part models (per-part sources)

The authored monolith scene is split into one Blender source per part
under `V12.Avatar/Source/parts/<folder>/<id>.blend` (metadata stamped on
the scene as `v12_part`). Sources are origin-centred on their anchor
point; placement tuning is a stamped `offset` (metres, bone space,
runtime-applied), not a remodel. Contributors edit only their own part blend,
then rebuild its GLB + manifest entry with
`V12.Avatar/Tools/build_parts.ps1 -Part <id>` (or all parts with no
argument). `Source/avatar_reference.blend` is the full scene for linking
as read-only context while editing a part. Blends and part GLBs are
Git-LFS tracked. `Tools/split_parts.py` regenerates the split from the
monolith; the monolith path (`export_parts.py`) still works unchanged.
Contributor instructions: `V12.Avatar/Source/README.md` (short version)
and [`AVATAR_PARTS.md`](AVATAR_PARTS.md) (full contract and walkthrough).

## Usage

```csharp
var avatar = new Element("Avatar");
avatar.AddComponent(new SkeletalManagerComponent { AssetPath = "v12://avatars/rig.glb" });
avatar.AddComponent(new AvatarComponent
{
    LibraryManifest = "v12://avatars/parts.json",
    DefinitionJson = definition.ToJson(),
});

// runtime editing
avatar.GetComponent<AvatarComponent>()!.SetPart(AvatarSlot.Head, "head_round_01");
avatar.GetComponent<AvatarComponent>()!.SetProportions(new AvatarProportions { ArmLength = 0.8f });
```

## Status

- Phase 1 shipped: definition/library/assembler, attachment (Bone) parts, fit
  rules, proportions, reach-limited IK, starter manifest.
- Phase 2: skinned body merge + proportion refit.
- Phase 3: player integration + definition replication + `PlayerLeave` cleanup.
- Phase 4: in-game editor UI, `.v12avatar` save/load/share, slot fallbacks.
- Phase 5: blendshape expressions.

# Building avatar parts in Blender (contributor guide)

How to add a new avatar part, or improve an existing one, and turn it
into the runtime GLB the engine assembles. This is the step-by-step
companion to the export contract in [`AVATAR.md`](AVATAR.md) and the
short guide kept beside the sources in
`V12.Avatar/Source/README.md`.

## The pipeline in one picture

```
Source/parts/<folder>/<id>.blend     authored in Blender (one file per part)
        |  Tools/build_parts.ps1 -Part <id>   (headless Blender, export_one.py)
        v
Samples/parts/<folder>/<id>.glb      generated runtime model - never hand-edit
Samples/parts.json                   manifest entry + sha256 hash (generated)
        |
        v
AvatarLibrary (V12.Avatar)           loads manifest, assembler places the part
```

Rules that make parallel work possible:

- **One `.blend` per part.** Different contributors editing different
  parts never conflict. Two people editing the *same* part blend cannot
  merge (binary file): second person rebases and redoes their edit.
  One person per part blend per branch.
- **The GLB is a build artifact.** Contributors commit the source
  blend, the generated GLB, and `parts.json` together, so the library
  works from a plain checkout without Blender.
- **Git LFS is required** (`git lfs install` once). Blends and part
  GLBs are LFS-tracked; without it you get pointer files, not models.

## Prerequisites

- Blender (the pipeline is exercised on 5.3; any recent 4.x/5.x with
  the stock glTF exporter should work). `build_parts.ps1` finds
  `blender.exe` on PATH or in the default Steam install; for the
  manual `blender` commands below, use the full path if needed.
- Git with Git LFS.
- PowerShell (Windows) for `build_parts.ps1`, or run `export_one.py`
  directly (see "Building by hand").

## The part contract

Every part, new or existing, must satisfy this. The exporter enforces
some of it; the rest is on the author and shows up in review.

| Aspect | Rule |
|---|---|
| File | `V12.Avatar/Source/parts/<folder>/<id>.blend`. The **filename must equal the part id** (`-Part <id>` finds files by name). Ids are snake_case: `top_shirt_01`, `head_cat_01`, `hand_block_01_r`. |
| Folder | Free-form grouping folder under `parts/` (`head`, `top`, `bottom`, `hand`, `shoes`, `tail`, ...). It becomes the GLB folder too. |
| Slot | One of `Body`, `Head`, `Face`, `HandLeft`, `HandRight`, `ShoeLeft`, `ShoeRight`, `Top`, `Bottom`, `Headwear`, `Optional` (`AvatarSlot`). One part per slot per side in a definition, so pick the slot the part occupies. |
| Anchor bone | A canonical bone from `parts.json` `bones`: `Hips`, `Spine`, `Chest`, `Neck`, `Head`, `LeftUpperArm`, `LeftLowerArm`, `LeftHand`, `RightUpperArm`, `RightLowerArm`, `RightHand`, `LeftThigh`, `LeftShin`, `LeftFoot`, `LeftToe`, `RightThigh`, `RightShin`, `RightFoot`, `RightToe`. Defaults: Body/Bottom→`Hips`, Head/Face/Headwear→`Head`, Hands→`Left/RightHand`, Shoes→`Left/RightFoot`, Top→`Chest`. `Optional` parts use their own declared bone. |
| Anchor point | Where the part's origin lands on the bone, computed from the part's bounding box: `bottom_center` (neck, sole, wrist, hem), `top_center` (waist, collar), `center` (face plates, props), `min_x`/`max_x` (sideways), `front_center`. Hands also get `anchorAtBoneTip` automatically. |
| Offset | Optional stamped `offset=[x,y,z]` in **metres, bone space**. Emitted to the manifest as `offsetX/Y/Z` (omitted when zero) and applied by the runtime at assembly in both rigged and rig-less placement. It is *not* baked into the GLB. This is the fix-up knob: if a part lands misplaced, adjust the offset and rebuild - no remodel, GLB hash unchanged. |
| Objects | Mesh and curve objects only (curves are converted to mesh at export; the cat's mouth line uses this). Default: every mesh/curve object in the file is the part. State them explicitly only if the file holds reference geometry. No stray meshes: the exporter warns `!! EXPECTED n NODES - EXPORT LEAKED OBJECTS` if the GLB node count differs from the part's object count. |
| Placement | Model around the **world origin**: the anchor point sits at (0,0,0) in the file. With `bottom_center` the part extends +Z from the origin (sole/neck/hem at z=0); with `top_center` it extends -Z (waist at z=0); `center` is centred on it. The exporter anchors by the same bounding-box rule and scales ×0.25 (authored scene ~7 units → shipped avatar ~1.75 m), so what sits at the origin in Blender is what lands on the bone. `avatar_reference.blend` keeps the original whole-scene coordinates for scale context only; it does not align in-place with origin-centred parts - final fit is checked on the assembled avatar. |
| Scale | Shipped size in metres should be in family with existing parts: head ≈ 0.50×0.50×0.59, shirt ≈ 0.44×0.22×0.22, pants ≈ 0.50×0.25×0.25, shoe ≈ 0.10×0.23×0.08, hand ≈ 0.10×0.01×0.12. The build prints the exported size; sanity-check it. |
| Materials | Slot names `Skin`, `Cloth`, `Hair`, `Eyes`, `Accessory`. Materials export through the Principled subset glTF supports; modifiers are applied at export (shape keys do not survive `export_apply`), so keep parts simple and baked-friendly. |
| Attachment | Rigid, bone-attached (`"attach": "Bone"` in the manifest). Skinned body parts are Phase 2 and not produced by this pipeline yet. |
| UVs | Every mesh needs a UV map if it will be textured. Blender primitives already carry a default cube-style unfold in `TEXCOORD_0`; replace it with a deliberate unwrap for painted textures. |

## Adding a new part, step by step

Example: a second jacket for the `Top` slot, `top_jacket_01`.

### 1. Copy the nearest existing part blend

```powershell
cd V12.Avatar\Source
Copy-Item parts\top\top_shirt_01.blend parts\top\top_jacket_01.blend
```

Copying inherits materials, placement scale, and stamp format from a
working part. The filename must be the new id.

### 2. Model it

Open the copy in Blender, delete the old objects, and model the new
part around the origin (see Placement: anchor point at (0,0,0)).
`File > Link` `../avatar_reference.blend` still works for scale and
proportion context - linked geometry is read-only and cannot be saved
into your file by accident - but note the reference keeps the original
whole-scene coordinates, so it does not sit in place behind your part.
Judge final fit on the assembled avatar (step 5). Do not edit the
reference file itself.

Practical notes:

- Rename objects to simple snake_case (`jacket_body`) if you will list
  them explicitly; names with spaces are painful to pass on the
  stamp command line.
- Keep the part to the objects that are the part. Anything else in the
  file (linked reference excluded) will export or trigger the leak
  warning.
- For a mirrored counterpart (right hand/shoe), do not model twice:
  stamp a second part with opposite slot/bone and `rotation=0,0,180`
  (step 3). The exporter emits a second GLB from the same objects,
  rotated in the manifest entry.

### 3. Stamp the part metadata

Metadata lives on the scene as the `v12_part` JSON property. Stamp it
headlessly (PowerShell-safe `key=value` form; a JSON object argument
also works from cmd/bash):

```powershell
blender -b .\parts\top\top_jacket_01.blend -P ..\Tools\stamp_part.py -- id=top_jacket_01 slot=Top folder=top bone=Chest anchor=bottom_center
```

- Required: `id`, `slot`, `folder`, `bone`, `anchor` (contract above).
- Optional: `objects=name1,name2` (defaults to all mesh/curve objects
  in the file), `exclude=name1,name2`, `rotation=x,y,z` (degrees,
  mirrored parts), `offset=x,y,z` (metres in bone space; the runtime
  placement adjustment - tune after seeing the assembled avatar, e.g.
  `offset=0,0.1,0` raises the part 10 cm along the bone's Y).
- Success prints `V12_STAMP_OK ...`. The stamp saves the file for you.

### 4. Build the part

```powershell
..\Tools\build_parts.ps1 -Part top_jacket_01
```

This runs Blender headlessly, writes
`Samples/parts/top/top_jacket_01.glb`, and upserts the part's entry
(fresh hash) into `Samples/parts.json`. Read the output:

- `V12_EXPORT_OK top_jacket_01 parts/top/top_jacket_01.glb hash=...`
  means success (Blender exits 0 even on script errors, so the build
  script matches this token, not the exit code).
- The printed size and node count must look sane, with no
  `LEAKED OBJECTS` warning.

Building by hand, without the script:

```powershell
blender -b .\parts\top\top_jacket_01.blend -P ..\Tools\export_one.py -- ..\Samples --manifest ..\Samples\parts.json
```

### 5. Verify in the manifest and in game

`Samples/parts.json` gains an entry like:

```json
{
  "id": "top_jacket_01",
  "slot": "Top",
  "attach": "Bone",
  "model": "parts/top/top_jacket_01.glb",
  "anchorBone": "Chest",
  "anchorAtBoneTip": false,
  "scale": 1.0,
  "hash": "ca4538d4b4b59338"
}
```

(`hash` is the first 16 hex chars of the GLB's sha256; the library
hash sent at join is built from these, so never edit them by hand -
rebuild instead.)

To see it on an avatar, point an `AvatarComponent` at
`Samples/parts.json` and select the part
(`SetPart(AvatarSlot.Top, "top_jacket_01")`; see Usage in
[`AVATAR.md`](AVATAR.md)). Check placement against the reference body:
anchor point, overlap with neighbouring slots, proportion sliders.

### 6. Commit and PR

Commit exactly three things:

1. `Source/parts/<folder>/<id>.blend`
2. `Samples/parts/<folder>/<id>.glb`
3. `Samples/parts.json`

Open the PR with a screenshot or turntable render of the part on the
reference avatar - reviewers cannot diff binaries, so the picture is
the review. One part per PR keeps conflicts and reverts trivial.

## Improving an existing part

Same flow, minus the copy/stamp: open the part's blend, edit, rebuild
with `-Part <id>`, commit the same three files. The manifest hash
changes; anything referencing the part id keeps working. If you change
the part's slot, bone, or anchor, re-stamp - but call that out in the
PR, since it changes how every avatar wearing it assembles.

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `V12_EXPORT_FAIL` ... `scene has no "v12_part" metadata` | The file was never stamped. Run step 3. |
| `SKIP <id>: nothing found` / `export produced nothing` | Objects named in the stamp do not exist in the file (renamed since stamping). Rename them back, or re-stamp with `objects=...` listing the current names. |
| `!! EXPECTED n NODES - EXPORT LEAKED OBJECTS` | Extra mesh/curve objects in the blend are being exported. Delete helpers, move them behind a linked reference, or stamp an explicit `objects=` list. |
| `-Part <id>` says no blends found | The blend filename is not `<id>.blend`. Rename the file (id in metadata and filename must agree). |
| Part lands offset in game | First try the stamped `offset` (metres, bone space): re-stamp with `offset=x,y,z`, rebuild - no remodel needed, GLB unchanged. If the whole orientation is wrong, check the `anchor` rule and that the anchor point is modelled at the origin. |
| Part is the wrong size | Authored scale drift: shipped size = authored × 0.25. Check the build's printed metres against the contract table. |
| Texture missing in game | No material assigned, or material slots not using the contract names. Also confirm the mesh has a UV map (`TEXCOORD_0` in the GLB). |
| Clone shows pointer files instead of blends | Git LFS not installed/initialised: `git lfs install`, then re-clone or `git lfs pull`. |
| Merge conflict on a `.blend` | Two people edited the same part. Second to merge rebases and redoes the edit on top; keep parts small so this stays cheap. Never resolve by picking a side blindly - open both and merge by eye. |

## Maintainers: rebuilding the whole library

- All parts: `V12.Avatar\Tools\build_parts.ps1` with no arguments.
- Legacy monolith export (unchanged):
  `blender -b "<avatar.blend>" -P Tools\export_parts.py -- "<output-dir>"`.
- Re-split a monolith into per-part sources (rewrites `Source/parts/`
  and `avatar_reference.blend`; the monolith is never modified):

  ```powershell
  cd V12.Avatar\Source
  blender -b "<avatar.blend>" -P ..\Tools\split_parts.py -- .
  ```

- Exporter knobs live at the top of `Tools/export_parts.py` (`SCALE`,
  `PARTS` for the monolith path). Per-part metadata lives in each
  blend's stamp, not in code.

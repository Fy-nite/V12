# Avatar part sources (contributor guide)

Full contract and step-by-step walkthrough (slots, bones, anchors,
troubleshooting): `../../Docs/AVATAR_PARTS.md`. This file is the short
version kept beside the sources.

Avatar models are authored in Blender, **one `.blend` per part**, under
`parts/<folder>/<id>.blend` (folder/id match the runtime manifest in
`../Samples/parts.json`). The GLBs in `../Samples/parts/` are generated
from these files - never edit a GLB by hand.

Install Git LFS first (`git lfs install`): part blends and GLBs are
LFS-tracked, and without it you only get pointer files.

Parallel work rule: **one person per part blend per branch.** Blends are
binary, so two people editing the same part blend cannot merge - they
rebase and redo the small edit. Different parts never conflict. Do not
edit `avatar_reference.blend`; link it instead (below).

## Edit an existing part

1. Open your part's blend (e.g. `parts/top/top_shirt_01.blend`). The
   part is modelled around the world origin: its anchor point (e.g.
   `bottom_center` = hem/neck/sole) sits at (0,0,0), extending +Z;
   `top_center` parts (waist) extend -Z from the origin. The exporter
   anchors by the same rule and scales ×0.25.
2. Need the rest of the body for scale context? `File > Link` ->
   `avatar_reference.blend` -> link its collections into your file as
   read-only context. Linked data cannot be edited or saved into your
   file by accident. Note the reference keeps the original whole-scene
   coordinates, so it does not align in-place behind an origin-centred
   part; check final fit on the assembled avatar after building.
3. Model, UV, texture as needed. Keep material slot names from the
   export contract in `../../Docs/AVATAR.md` (`Skin`, `Cloth`, `Hair`,
   `Eyes`, `Accessory`).
4. Rebuild just your part (writes the GLB + fresh hash into
   `../Samples/parts.json`):

   ```powershell
   ..\Tools\build_parts.ps1 -Part top_shirt_01
   ```

   (`-Part` optional: no argument rebuilds every part.)
5. Commit exactly three things: your `.blend`, the generated `.glb`,
   and `../Samples/parts.json`. Open a PR; reviewers check the rendered
   result, not the binary diff.

## Add a new part

1. Copy the nearest existing part blend to
   `parts/<folder>/<your_id>.blend`, open it, delete its objects, and
   model the new part (keep the same world-space placement conventions).
2. Stamp its metadata (id, slot, folder, bone, anchor must match a slot
   and bone in `../Samples/parts.json`):

   ```powershell
   blender -b .\parts\top\top_jacket_01.blend -P ..\Tools\stamp_part.py -- id=top_jacket_01 slot=Top folder=top bone=Chest anchor=bottom_center
   ```

   Anchors: `bottom_center` (neck/sole/wrist/hem), `top_center`
   (waist/collar), `center`, `min_x`, `max_x`. Optional args:
   `objects=name1,name2` (defaults to all mesh/curve objects),
   `rotation=x,y,z` (degrees, for mirrored parts), `offset=x,y,z`
   (metres in bone space - the placement fix-up knob if the part lands
   wrong in game; runtime-applied, GLB unchanged).
3. Build it with `-Part <your_id>` as above and commit the same three
   things. The manifest entry is generated for you.

## Maintainers: re-splitting from the monolith

The authored monolith scene is split by:

```powershell
blender -b "<avatar.blend>" -P ..\Tools\split_parts.py -- .
```

(run from this folder). It rewrites every part blend and
`avatar_reference.blend` from the `PARTS` table in
`../Tools/export_parts.py`. The monolith itself is never modified.
Full export of a monolith (legacy path) still works via
`export_parts.py` directly.

"""
Split the monolithic authored avatar scene into one .blend per part.

Headless:
    blender -b "<monolith.blend>" -P split_parts.py -- "<source-dir>"

Writes <source-dir>/parts/<folder>/<id>.blend for every entry in
export_parts.PARTS - only that part's objects, re-centred so the part's
anchor point sits at the world origin (0,0,0) - with the part metadata
stamped on the scene as the JSON custom property "v12_part" (read back
by export_one.py), including an "offset" of [0,0,0] metres that the
runtime applies in bone space (see export_parts.export_part). Also writes
<source-dir>/avatar_reference.blend: the whole scene minus the duplicate
"shirts.*" collections, for linking into a part file as visual context
while editing. The monolith is never modified.
"""

import bpy
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import export_parts  # noqa: E402  (PARTS table; main() is __main__-guarded)


def resolve_out_dir():
    argv = sys.argv
    if "--" in argv:
        rest = argv[argv.index("--") + 1:]
        if rest:
            return os.path.abspath(rest[0])
    return os.path.join(os.path.dirname(bpy.data.filepath), "v12_avatar_source")


def part_objects(part):
    """The part's objects, without export_parts.collect's curve conversion:
    split files must keep the original curve objects editable."""
    if part.get("objects"):
        objs = [bpy.data.objects[n] for n in part["objects"] if n in bpy.data.objects]
    else:
        col = bpy.data.collections.get(part.get("collection", ""))
        if col is None:
            return []
        objs = [o for o in col.all_objects if o.type in {"MESH", "CURVE"}]
        exclude = set(part.get("exclude", []))
        objs = [o for o in objs if o.name not in exclude]
    return objs


def centre_on_anchor(part, objs):
    """Shift the kept objects so the part's anchor point is at the origin.
    The exporter still recentres by the same anchor rule from the bounding
    box (now ~0), so exported geometry is unchanged; the win is purely
    authoring ergonomics: orbit/UV around (0,0,0) in every part file."""
    lo, hi = export_parts.bounds(objs)
    anchor = export_parts.anchor_point(part.get("anchor", "bottom_center"), lo, hi)
    for o in objs:
        o.location = o.location - anchor
    bpy.context.view_layer.update()
    return anchor


def prune_to(keep):
    """Delete every object not in keep, then drop emptied collections and orphans."""
    keep_names = {o.name for o in keep}
    for o in list(bpy.data.objects):
        if o.name not in keep_names:
            bpy.data.objects.remove(o, do_unlink=True)
    changed = True
    while changed:
        changed = False
        for col in list(bpy.data.collections):
            if not col.all_objects and col != bpy.context.scene.collection:
                bpy.data.collections.remove(col)
                changed = True
    try:
        bpy.ops.outliner.orphans_purge(do_local_ids=True, do_linked_ids=True, do_recursive=True)
    except Exception as exc:  # orphan data only bloats the file; never fatal
        print(f"  (orphan purge skipped: {exc})")


def main():
    src = os.path.abspath(bpy.data.filepath)
    out_root = resolve_out_dir()
    print(f"V12 avatar split: {src} -> {out_root}")

    for part in export_parts.PARTS:
        bpy.ops.wm.open_mainfile(filepath=src)
        objs = part_objects(part)
        if not objs:
            print(f"  SKIP {part['id']}: nothing found")
            continue
        prune_to(objs)
        anchor = centre_on_anchor(part, objs)
        stamped = dict(part)
        stamped.setdefault("offset", [0.0, 0.0, 0.0])
        bpy.context.scene["v12_part"] = json.dumps(stamped)
        bpy.context.scene["v12_source"] = src
        folder = os.path.join(out_root, "parts", part["folder"])
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(folder, part["id"] + ".blend")
        bpy.ops.wm.save_as_mainfile(filepath=path)
        names = ", ".join(o.name for o in objs)
        print(f"  WROTE parts/{part['folder']}/{part['id']}.blend ({len(objs)} object(s): {names}; "
              f"anchor {tuple(round(v, 3) for v in anchor)} -> origin)")

    # Reference scene: everything, minus duplicated layout collections.
    bpy.ops.wm.open_mainfile(filepath=src)
    for col in list(bpy.data.collections):
        if re.fullmatch(r"shirts\.\d+", col.name) or col.name == "Collection.001":
            bpy.data.collections.remove(col)
    try:
        bpy.ops.outliner.orphans_purge(do_local_ids=True, do_linked_ids=True, do_recursive=True)
    except Exception:
        pass
    ref_path = os.path.join(out_root, "avatar_reference.blend")
    bpy.ops.wm.save_as_mainfile(filepath=ref_path)
    print(f"  WROTE avatar_reference.blend (link this into a part file for context)")

    print("V12_SPLIT_OK")


if __name__ == "__main__":
    main()

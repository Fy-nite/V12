"""
V12 avatar part exporter (v2 - matches the authored avatar scene).

Headless:
    blender -b "<path-to-avatar.blend>" -P export_parts.py -- "<output-dir>"

Each PART below is exported as one GLB at parts/<folder>/<id>.glb. Before
exporting, the part's objects are translated so its ANCHOR point sits at the
origin, and scaled by SCALE so the avatar comes out ~1.75 m tall. That is what
lets the runtime place a part at a joint without baking offsets into code.

Anchors:
  bottom_center  neck / hem / sole / wrist
  top_center     waist / collar
  center         face plate, props
  min_x, max_x   sideways anchor (wrist on one side of a hand)

A parts.json manifest is written to the output root with the sha256 prefix of
every GLB already filled in, so there is no hashing by hand. A part's stamped
"offset" (metres, bone space) is emitted as offsetX/Y/Z for the runtime to
apply at assembly; it is deliberately not baked into the GLB.
"""

import bpy
import hashlib
import json
import os
import sys
from mathutils import Vector

# Authored scene is ~7 units tall; scale to a ~1.75 m avatar.
SCALE = 0.25

# ── What is what ────────────────────────────────────────────────────────────
# objects: explicit object list (preferred - collections contain display props)
# collection: fall back to every mesh/curve in a collection
PARTS = [
    # Heads
    {"id": "head_cat_01", "slot": "Head", "collection": "cat",
     "anchor": "bottom_center", "folder": "head", "bone": "Head",
     "rotation": (0.0, 180.0, 0.0)},

    # Cheese block - a tail accessory in progress. Optional = it never appears
    # in a default avatar; attach it once the tail rig exists.
    {"id": "tail_cheese_01", "slot": "Optional", "objects": ["Cube"],
     "anchor": "center", "folder": "tail", "bone": "Hips"},

    # Hands. The small hand is palm + 4 fingers; Cube.012..017 in the same
    # collection are a second (chunkier) hand parked off to the side, so they
    # are excluded. Origin = wrist (bottom centre). The right hand reuses the
    # same mesh flipped 180 degrees about Z.
    {"id": "hand_block_01", "slot": "HandLeft",
     "objects": ["palm", "Cube.006", "Cube.007", "Cube.008", "Cube.009"],
     "anchor": "bottom_center", "folder": "hand", "bone": "LeftHand"},
    {"id": "hand_block_01_r", "slot": "HandRight",
     "objects": ["palm", "Cube.006", "Cube.007", "Cube.008", "Cube.009"],
     "anchor": "bottom_center", "folder": "hand", "bone": "RightHand",
     "rotation": (0.0, 0.0, 180.0)},

    # Feet. One GLB per side; the objects are separate meshes.
    {"id": "shoe_block_01", "slot": "ShoeLeft", "objects": ["left foot"],
     "anchor": "bottom_center", "folder": "shoes", "bone": "LeftFoot",
     "rotation": (0.0, 180.0, 0.0)},
    {"id": "shoe_block_01_r", "slot": "ShoeRight", "objects": ["right foot"],
     "anchor": "bottom_center", "folder": "shoes", "bone": "RightFoot",
     "rotation": (0.0, 180.0, 0.0)},

    # Clothing
    {"id": "top_shirt_01", "slot": "Top", "objects": ["shirt 1"],
     "anchor": "bottom_center", "folder": "top", "bone": "Chest",
     "rotation": (0.0, 180.0, 0.0)},
    {"id": "top_shirt_02", "slot": "Top", "objects": ["shirt 2"],
     "anchor": "bottom_center", "folder": "top", "bone": "Chest",
     "rotation": (0.0, 180.0, 0.0)},
    {"id": "bottom_pants_01", "slot": "Bottom", "objects": ["pants 1"],
     "anchor": "top_center", "folder": "bottom", "bone": "Hips",
     "rotation": (0.0, 180.0, 0.0)},
    {"id": "bottom_pants_02", "slot": "Bottom", "objects": ["pants 2"],
     "anchor": "top_center", "folder": "bottom", "bone": "Hips",
     "rotation": (0.0, 180.0, 0.0)},
    {"id": "bottom_skirt_01", "slot": "Bottom", "objects": ["skirt"],
     "anchor": "top_center", "folder": "bottom", "bone": "Hips",
     "rotation": (0.0, 180.0, 0.0)},
]

BONES = [
    "Hips", "Spine", "Chest", "Neck", "Head",
    "LeftUpperArm", "LeftLowerArm", "LeftHand",
    "RightUpperArm", "RightLowerArm", "RightHand",
    "LeftThigh", "LeftShin", "LeftFoot", "LeftToe",
    "RightThigh", "RightShin", "RightFoot", "RightToe",
]

DEFAULT_OUT = "//v12_parts"


def resolve_out_dir():
    argv = sys.argv
    if "--" in argv:
        rest = argv[argv.index("--") + 1:]
        if rest:
            return os.path.abspath(rest[0])
    return bpy.path.abspath(DEFAULT_OUT)


def collect(part):
    if part.get("objects"):
        objs = [bpy.data.objects[n] for n in part["objects"] if n in bpy.data.objects]
    else:
        col = bpy.data.collections.get(part.get("collection", ""))
        if col is None:
            return []
        objs = [o for o in col.all_objects if o.type in {"MESH", "CURVE"}]
        exclude = set(part.get("exclude", []))
        objs = [o for o in objs if o.name not in exclude]

    # Curves (the cat's mouth line) become meshes so they survive glTF.
    curves = [o for o in objs if o.type == "CURVE"]
    if curves:
        deselect_all()
        for o in curves:
            o.select_set(True)
        bpy.context.view_layer.objects.active = curves[0]
        bpy.ops.object.convert(target="MESH")
        objs = [o for o in objs if o.type == "MESH"]

    return [o for o in objs if o.type == "MESH"]


def deselect_all():
    """Clear the selection directly. bpy.ops.object.select_all can silently fail
    in background mode, which leaks the previous part's objects into the next
    export (that is how a hand ended up inside a shoe GLB)."""
    for o in bpy.data.objects:
        o.select_set(False)


def bounds(objs):
    lo = Vector((1e18, 1e18, 1e18))
    hi = Vector((-1e18, -1e18, -1e18))
    for o in objs:
        for corner in o.bound_box:
            w = o.matrix_world @ Vector(corner)
            lo = Vector((min(lo[i], w[i]) for i in range(3)))
            hi = Vector((max(hi[i], w[i]) for i in range(3)))
    return lo, hi


def anchor_point(rule, lo, hi):
    cx, cy, cz = (lo + hi) * 0.5
    return {
        "bottom_center": Vector((cx, cy, lo.z)),
        "top_center": Vector((cx, cy, hi.z)),
        "center": Vector((cx, cy, cz)),
        "min_x": Vector((lo.x, cy, cz)),
        "max_x": Vector((hi.x, cy, cz)),
        "front_center": Vector((cx, lo.y, cz)),
    }.get(rule, Vector((cx, cy, lo.z)))


def glb_counts(path):
    """node/mesh counts straight from the GLB JSON chunk, so a leaked object is
    caught here instead of showing up as a stray limb in the scene."""
    import struct

    with open(path, "rb") as f:
        data = f.read()

    if len(data) < 20 or data[:4] != b"glTF":
        return -1, -1

    json_len = struct.unpack_from("<I", data, 12)[0]
    doc = json.loads(data[20:20 + json_len].decode("utf-8"))
    return len(doc.get("nodes", [])), len(doc.get("meshes", []))


def export_part(part, out_root):
    objs = collect(part)
    if not objs:
        print(f"  SKIP {part['id']}: nothing found")
        return None

    lo, hi = bounds(objs)
    anchor = anchor_point(part.get("anchor", "bottom_center"), lo, hi)
    size = (hi - lo) * SCALE

    snap = {o.name: (o.location.copy(), o.scale.copy()) for o in objs}
    for o in objs:
        o.location = (o.location - anchor) * SCALE
        o.scale = o.scale * SCALE

    # Blender caches matrix_world/dimensions per depsgraph: without this the
    # NEXT part (or a part sharing objects) is measured against stale bounds.
    bpy.context.view_layer.update()

    deselect_all()
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]

    folder = os.path.join(out_root, "parts", part["folder"])
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, part["id"] + ".glb")

    bpy.ops.export_scene.gltf(
        filepath=path,
        export_format="GLB",
        use_selection=True,
        export_apply=True,
        export_yup=True,
        export_animations=False,
        export_skins=True,
        export_materials="EXPORT",
    )

    for name, (loc, scale) in snap.items():
        bpy.data.objects[name].location = loc
        bpy.data.objects[name].scale = scale
    bpy.context.view_layer.update()

    digest = hashlib.sha256(open(path, "rb").read()).hexdigest()[:16]

    nodes, meshes = glb_counts(path)
    ok = nodes == len(objs)
    print(f"  {part['folder']}/{part['id']}.glb  "
          f"{len(objs)} mesh(es)  {size.x:.2f}x{size.y:.2f}x{size.z:.2f} m  "
          f"nodes={nodes}  hash={digest}"
          + ("" if ok else f"  !! EXPECTED {len(objs)} NODES - EXPORT LEAKED OBJECTS"))

    entry = {
        "id": part["id"],
        "slot": part["slot"],
        "attach": "Bone",
        "model": f"parts/{part['folder']}/{part['id']}.glb",
        "anchorBone": part.get("bone", ""),
        "anchorAtBoneTip": part["slot"] in {"HandLeft", "HandRight"},
        "scale": 1.0,
        "hash": digest,
    }
    if part.get("rotation"):
        entry["rotationX"], entry["rotationY"], entry["rotationZ"] = part["rotation"]
    # Offset (metres, bone space) is NOT baked into the GLB: the runtime
    # applies manifest OffsetX/Y/Z at assembly (AvatarPartAttachmentComponent),
    # so retuning placement is a stamp + manifest rebuild, no re-export.
    offset = part.get("offset") or [0.0, 0.0, 0.0]
    if any(abs(float(v)) > 0 for v in offset):
        entry["offsetX"], entry["offsetY"], entry["offsetZ"] = (float(v) for v in offset)
    return entry


def main():
    out = resolve_out_dir()
    os.makedirs(out, exist_ok=True)
    print(f"V12 avatar export -> {out}  (scale {SCALE})")

    entries = []
    for part in PARTS:
        entry = export_part(part, out)
        if entry:
            entries.append(entry)

    manifest = {
        "id": "core-avatars",
        "version": 1,
        "bones": BONES,
        "parts": entries,
    }
    manifest_path = os.path.join(out, "parts.json")
    with open(manifest_path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)

    print(f"\n{len(entries)} part(s) + manifest -> {manifest_path}")


if __name__ == "__main__":
    main()
